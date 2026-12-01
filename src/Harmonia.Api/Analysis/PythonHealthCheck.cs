using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Harmonia.Api.Analysis;

/// <summary>Ready only once Python, librosa and the analyzer module are loaded.</summary>
internal sealed class PythonHealthCheck(IMusicAnalyzer analyzer) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(analyzer.IsReady
            ? HealthCheckResult.Healthy("Python runtime loaded.")
            : HealthCheckResult.Unhealthy("Python runtime is still initialising."));
}
