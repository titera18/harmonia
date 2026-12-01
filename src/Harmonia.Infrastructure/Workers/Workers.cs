using Harmonia.Application;
using Harmonia.Application.Abstractions;
using Harmonia.Application.UseCases;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Harmonia.Infrastructure.Workers;

/// <summary>Drains the backlog with <see cref="AnalysisOptions.WorkerCount"/> parallel loops.</summary>
internal sealed class AnalysisWorker(
    IAnalysisBacklog backlog,
    IMusicAnalyzer analyzer,
    RunAnalysis runAnalysis,
    IOptions<AnalysisOptions> options,
    ILogger<AnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.WarmUpOnStartup)
        {
            try
            {
                await analyzer.WarmUpAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep serving: /health/ready reports not-ready and the next job retries init.
                logger.LogError(ex, "Analyzer warm-up failed");
            }
        }

        var loops = Enumerable.Range(0, options.Value.WorkerCount).Select(_ => ConsumeAsync(stoppingToken));
        await Task.WhenAll(loops);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in backlog.DequeueAllAsync(stoppingToken))
        {
            await runAnalysis.HandleAsync(id, stoppingToken);
        }
    }
}

/// <summary>Evicts finished analyses after the retention period, once a minute.</summary>
internal sealed class RetentionWorker(PurgeExpiredAnalyses purge, TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await purge.HandleAsync(stoppingToken);
        }
    }
}
