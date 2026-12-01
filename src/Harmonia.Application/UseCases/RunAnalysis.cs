using Harmonia.Application.Abstractions;
using Harmonia.Domain.Analyses;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Harmonia.Application.UseCases;

/// <summary>
/// Runs one queued analysis to completion. Called by the worker, which makes it the
/// single writer of the aggregate: clients only <em>request</em> cancellation.
/// </summary>
public sealed class RunAnalysis(
    IAnalysisRepository repository,
    IMusicAnalyzer analyzer,
    IAudioStorage storage,
    IAnalysisCancellation cancellation,
    IDomainEventPublisher events,
    IOptions<AnalysisOptions> options,
    TimeProvider time,
    ILogger<RunAnalysis> logger)
{
    public async Task HandleAsync(AnalysisId id, CancellationToken stoppingToken)
    {
        if (await repository.GetAsync(id, stoppingToken) is not { } analysis) return; // purged meanwhile

        var clientToken = cancellation.TokenFor(id);
        try
        {
            if (clientToken.IsCancellationRequested)
            {
                analysis.Cancel("Canceled before it started.", time.GetUtcNow());
                return;
            }

            using var timeout = new CancellationTokenSource(options.Value.Timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(clientToken, timeout.Token, stoppingToken);

            analysis.Start(time.GetUtcNow());
            await CommitAsync(analysis, stoppingToken);
            logger.LogInformation("Analysis {AnalysisId} started ({FileName})", id, analysis.Audio.FileName);

            try
            {
                var report = await analyzer.AnalyzeAsync(
                    id,
                    storage.Locate(id, analysis.Audio.Format),
                    async stage =>
                    {
                        analysis.Advance(stage, time.GetUtcNow());
                        await CommitAsync(analysis, stoppingToken);
                    },
                    linked.Token);

                analysis.Complete(report, time.GetUtcNow());
                logger.LogInformation("Analysis {AnalysisId} succeeded", id);
            }
            catch (OperationCanceledException) when (clientToken.IsCancellationRequested)
            {
                analysis.Cancel("Canceled by client.", time.GetUtcNow());
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                analysis.Fail($"Timed out after {options.Value.TimeoutSeconds}s.", time.GetUtcNow());
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                analysis.Cancel("Server is shutting down.", time.GetUtcNow());
            }
            catch (AudioAnalysisException ex)
            {
                logger.LogWarning(ex, "Analysis {AnalysisId} could not read the audio", id);
                analysis.Fail($"Could not analyse audio: {ex.Message}", time.GetUtcNow());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Unknown failure: log the details, do not leak them to clients.
                logger.LogError(ex, "Analysis {AnalysisId} failed", id);
                analysis.Fail("Unexpected error while analysing the audio.", time.GetUtcNow());
            }
        }
        finally
        {
            storage.Delete(id, analysis.Audio.Format);
            cancellation.Forget(id);
            await CommitAsync(analysis, CancellationToken.None);
        }
    }

    private async Task CommitAsync(Analysis analysis, CancellationToken cancellationToken)
    {
        await repository.SaveAsync(analysis, cancellationToken);
        await events.PublishAsync(analysis.DequeueEvents(), cancellationToken);
    }
}
