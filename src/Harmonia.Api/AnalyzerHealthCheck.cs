using Harmonia.Application.Abstractions;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Harmonia.Api;

/// <summary>Ready only once the analyzer (Python, librosa and analyzer.py) is loaded.</summary>
internal sealed class AnalyzerHealthCheck(IMusicAnalyzer analyzer) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(analyzer.IsReady
            ? HealthCheckResult.Healthy("Analyzer loaded.")
            : HealthCheckResult.Unhealthy("Analyzer is still initialising."));
}
