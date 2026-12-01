using Harmonia.Api.Analysis;
using Microsoft.Extensions.Options;

namespace Harmonia.Api.Jobs;

/// <summary>Evicts finished jobs after <see cref="AnalysisOptions.JobRetentionMinutes"/>.</summary>
internal sealed class JobCleanupService(
    JobStore store,
    IOptions<AnalysisOptions> options,
    TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Sweep();
        }
    }

    internal int Sweep()
    {
        var cutoff = time.GetUtcNow() - TimeSpan.FromMinutes(options.Value.JobRetentionMinutes);
        var removed = 0;
        foreach (var job in store.All)
        {
            if (job.CompletedAt is { } done && done < cutoff && store.Remove(job.Id)) removed++;
        }
        return removed;
    }
}
