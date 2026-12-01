# syntax=docker/dockerfile:1

# ---- build -------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first (cached layer): solution-level props + every project file.
COPY Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Harmonia.Domain/Harmonia.Domain.csproj src/Harmonia.Domain/
COPY src/Harmonia.Application/Harmonia.Application.csproj src/Harmonia.Application/
COPY src/Harmonia.Infrastructure/Harmonia.Infrastructure.csproj src/Harmonia.Infrastructure/
COPY src/Harmonia.Api/Harmonia.Api.csproj src/Harmonia.Api/
RUN dotnet restore src/Harmonia.Api/Harmonia.Api.csproj
COPY src/ src/
RUN dotnet publish src/Harmonia.Api/Harmonia.Api.csproj -c Release -o /app --no-restore

# ---- provision Python at build time -----------------------------------------
# --warmup downloads the standalone CPython used by CSnakes, creates the venv and
# pip-installs librosa, so containers start ready instead of installing at boot.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS python
WORKDIR /app
COPY --from=build /app .
ENV HOME=/home/app
RUN mkdir -p $HOME && dotnet Harmonia.Api.dll --warmup

# ---- runtime -----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV HOME=/home/app \
    ASPNETCORE_HTTP_PORTS=8080 \
    # librosa/numba write caches; keep them in a writable place
    NUMBA_CACHE_DIR=/tmp/numba
COPY --from=python --chown=app:app /home/app /home/app
COPY --from=python --chown=app:app /app /app
USER app
EXPOSE 8080
# Orchestrators should probe /health/live (liveness) and /health/ready (Python loaded).
ENTRYPOINT ["dotnet", "Harmonia.Api.dll"]
