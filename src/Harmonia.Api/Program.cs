using System.Threading.RateLimiting;
using CSnakes.Runtime;
using Harmonia.Api.Analysis;
using Harmonia.Api.Endpoints;
using Harmonia.Api.Jobs;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// ---- Options ---------------------------------------------------------------
builder.Services.AddOptions<AnalysisOptions>()
    .Bind(builder.Configuration.GetSection(AnalysisOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

var maxUploadBytes = builder.Configuration.GetValue($"{AnalysisOptions.SectionName}:MaxUploadMegabytes", 30) * 1024L * 1024L;
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = maxUploadBytes + 64 * 1024);
builder.Services.Configure<FormOptions>(f => f.MultipartBodyLengthLimit = maxUploadBytes);

// ---- Python (CSnakes) ------------------------------------------------------
// Downloads a standalone CPython on first run, creates a venv and installs
// python/requirements.txt. In Docker this happens at build time (see --warmup).
var pythonHome = Path.Join(AppContext.BaseDirectory, "python");
builder.Services
    .WithPython()
    .WithHome(pythonHome)
    .FromRedistributable("3.12")
    .WithVirtualEnvironment(builder.Configuration["Python:VirtualEnvironment"] ?? Path.Join(pythonHome, ".venv"))
    .WithPipInstaller();

// ---- Application services --------------------------------------------------
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<JobStore>();
builder.Services.AddSingleton<IMusicAnalyzer, PythonMusicAnalyzer>();
builder.Services.AddHostedService<AnalysisWorker>();
builder.Services.AddHostedService<JobCleanupService>();

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info.Title = "Harmonia — Music Analysis API";
    doc.Info.Description = "BPM, key, chords and song structure, powered by librosa running in-process via CSnakes.";
    return Task.CompletedTask;
}));

builder.Services.AddHealthChecks()
    .AddCheck<PythonHealthCheck>("python", tags: ["ready"]);

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(AnalysisEndpoints.UploadRateLimitPolicy, http =>
        RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("RateLimit:UploadsPerMinute", 10),
                Window = TimeSpan.FromMinutes(1),
            }));
});

var app = builder.Build();

// `dotnet Harmonia.Api.dll --warmup` provisions Python + packages and exits.
// Used by the Dockerfile so containers start ready instead of pip-installing at boot.
if (args.Contains("--warmup"))
{
    await app.Services.GetRequiredService<IMusicAnalyzer>().WarmUpAsync(CancellationToken.None);
    Console.WriteLine("Python environment provisioned.");
    return;
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRateLimiter();

app.MapOpenApi();
app.MapScalarApiReference(o => o.WithTitle("Harmonia API"));
app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

app.MapAnalysisEndpoints();

app.Run();

public partial class Program;
