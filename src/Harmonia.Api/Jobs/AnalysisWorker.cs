using CSnakes.Runtime;
using Harmonia.Api.Analysis;
using Microsoft.Extensions.Options;

namespace Harmonia.Api.Jobs;

/// <summary>Consumes the job queue with <see cref="AnalysisOptions.WorkerCount"/> parallel loops.</summary>
internal sealed class AnalysisWorker(
    JobStore store,
    IMusicAnalyzer analyzer,
    IOptions<AnalysisOptions> options,
    TimeProvider time,
    ILogger<AnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = options.Value;

        if (opts.WarmUpOnStartup)
        {
            try
            {
                await analyzer.WarmUpAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep serving: /health reports not-ready and the next job retries init.
                logger.LogError(ex, "Python warm-up failed");
            }
        }

        var loops = Enumerable.Range(0, opts.WorkerCount).Select(_ => ConsumeAsync(stoppingToken));
        await Task.WhenAll(loops);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in store.Queue.ReadAllAsync(stoppingToken))
        {
            await ProcessAsync(job, stoppingToken);
        }
    }

    internal async Task ProcessAsync(AnalysisJob job, CancellationToken stoppingToken)
    {
        if (job.CancellationToken.IsCancellationRequested)
        {
            job.MarkCanceled("Canceled before it started.", time.GetUtcNow());
            DeleteFile(job.AudioPath);
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.JobTimeoutSeconds), time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            job.CancellationToken, timeout.Token, stoppingToken);

        job.MarkRunning(time.GetUtcNow());
        logger.LogInformation("Job {JobId} started ({FileName})", job.Id, job.FileName);

        try
        {
            var progress = new SyncProgress<AnalysisProgress>(job.ReportProgress);
            var result = await analyzer.AnalyzeAsync(job.Id.ToString("N"), job.AudioPath, progress, linked.Token);
            job.MarkSucceeded(result, time.GetUtcNow());
            logger.LogInformation("Job {JobId} succeeded", job.Id);
        }
        catch (OperationCanceledException) when (job.CancellationToken.IsCancellationRequested)
        {
            job.MarkCanceled("Canceled by client.", time.GetUtcNow());
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            job.MarkFailed($"Timed out after {options.Value.JobTimeoutSeconds}s.", time.GetUtcNow());
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            job.MarkCanceled("Server is shutting down.", time.GetUtcNow());
        }
        catch (PythonInvocationException ex)
        {
            // Surface the Python error type/message (e.g. bad audio) without the C# stack.
            var message = ex.InnerException?.Message ?? ex.Message;
            logger.LogWarning(ex, "Job {JobId} failed in Python", job.Id);
            job.MarkFailed($"Could not analyse audio: {message}", time.GetUtcNow());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobId} failed", job.Id);
            job.MarkFailed("Unexpected error while analysing the audio.", time.GetUtcNow());
        }
        finally
        {
            DeleteFile(job.AudioPath);
        }
    }

    private void DeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException ex) { logger.LogWarning(ex, "Could not delete {Path}", path); }
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, reports synchronously (no SynchronizationContext post).</summary>
    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
