using System.Threading.RateLimiting;
using Harmonia.Api;
using Harmonia.Api.Endpoints;
using Harmonia.Application;
using Harmonia.Application.Abstractions;
using Harmonia.Infrastructure;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http.Features;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// ---- Composition root --------------------------------------------------------
builder.Services.AddOptions<AnalysisOptions>()
    .Bind(builder.Configuration.GetSection(AnalysisOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services
    .AddHarmoniaApplication()
    .AddHarmoniaInfrastructure(builder.Configuration["Python:VirtualEnvironment"]);

// ---- HTTP concerns -----------------------------------------------------------
var uploadLimit = builder.Configuration.GetSection(AnalysisOptions.SectionName).Get<AnalysisOptions>()?.MaxUploadBytes
                  ?? new AnalysisOptions().MaxUploadBytes;
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = uploadLimit + 64 * 1024);
builder.Services.Configure<FormOptions>(f => f.MultipartBodyLengthLimit = uploadLimit);

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info.Title = "Harmonia — Music Analysis API";
    doc.Info.Description = "BPM, key, chords and song structure, powered by librosa running in-process via CSnakes.";
    return Task.CompletedTask;
}));

builder.Services.AddHealthChecks()
    .AddCheck<AnalyzerHealthCheck>("analyzer", tags: ["ready"]);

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

await app.RunAsync();

public partial class Program;
