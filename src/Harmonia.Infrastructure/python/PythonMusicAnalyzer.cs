using System.Diagnostics;
using CSnakes.Runtime;
using CSnakes.Runtime.Python;
using Harmonia.Application;
using Harmonia.Application.Abstractions;
using Harmonia.Domain.Analyses;
using Harmonia.Domain.Music;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Harmonia.Infrastructure.Python;

/// <summary>
/// Adapter for <see cref="IMusicAnalyzer"/>: calls <c>python/analyzer.py</c> in-process through
/// the <see cref="IAnalyzer"/> wrapper that CSnakes generates at build time.
/// </summary>
internal sealed class PythonMusicAnalyzer(
    IServiceProvider services,
    IOptions<AnalysisOptions> options,
    ILogger<PythonMusicAnalyzer> logger) : IMusicAnalyzer, IDisposable
{
    private static readonly ActivitySource Activity = new("Harmonia.Analysis");

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile IAnalyzer? _module;

    public bool IsReady => _module is not null;

    public async Task WarmUpAsync(CancellationToken cancellationToken) => await GetModuleAsync(cancellationToken);

    public async Task<MusicReport> AnalyzeAsync(
        AnalysisId id,
        string audioLocation,
        Func<AnalysisStage, Task> onStage,
        CancellationToken cancellationToken)
    {
        var py = await GetModuleAsync(cancellationToken);
        var opts = options.Value;
        var jobId = id.Value.ToString("N");

        try
        {
            await Stage(AnalysisStage.Decoding, () => py.Load(jobId, audioLocation, opts.MaxAudioSeconds));
            var tempo = await Stage(AnalysisStage.Tempo, () => py.Tempo(jobId));
            var chords = await Stage(AnalysisStage.Chords, () => py.Chords(jobId));
            var key = await Stage(AnalysisStage.Key, () => py.Key(jobId));
            var structure = await Stage(AnalysisStage.Structure, () => py.Structure(jobId));
            var summary = await Stage(AnalysisStage.Summary, () => py.Summary(jobId));
            var chromagram = await Stage(AnalysisStage.Chromagram, () => ReadChromagram(py, jobId, opts.ChromagramMaxColumns));

            return PythonReportMapper.ToReport(summary, tempo, key, chords, structure, chromagram);
        }
        catch (PythonInvocationException ex)
        {
            // Translate the technology-specific error into the port's contract.
            throw new AudioAnalysisException(ex.InnerException?.Message ?? ex.Message, ex);
        }
        finally
        {
            // Never leave decoded audio in the Python process, even on failure or cancel.
            py.Release(jobId);
        }

        async Task<T> Stage<T>(AnalysisStage stage, Func<T> call)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await onStage(stage);
            using var activity = Activity.StartActivity($"python.{stage.Name()}");
            activity?.SetTag("analysis.id", id.ToString());
            var sw = Stopwatch.StartNew();
            // Python calls are synchronous and hold the GIL: keep them off request threads.
            var result = await Task.Run(call, CancellationToken.None);
            logger.LogDebug("Analysis {AnalysisId} stage {Stage} took {Elapsed} ms", id, stage, sw.ElapsedMilliseconds);
            return result;
        }
    }

    /// <summary>
    /// Reads the NumPy float32 matrix through the Python buffer protocol: the span points
    /// straight at NumPy's memory and is copied once into managed rows.
    /// </summary>
    private static float[][] ReadChromagram(IAnalyzer py, string jobId, int maxColumns)
    {
        using var buffer = py.Chromagram(jobId, maxColumns);
        var span = buffer.AsFloatReadOnlySpan2D();
        var rows = new float[span.Height][];
        for (var r = 0; r < span.Height; r++)
        {
            rows[r] = span.GetRowSpan(r).ToArray();
        }
        return rows;
    }

    private async Task<IAnalyzer> GetModuleAsync(CancellationToken cancellationToken)
    {
        if (_module is { } ready) return ready;

        await _initLock.WaitAsync(cancellationToken);
        try
        {
            if (_module is { } raced) return raced;

            logger.LogInformation("Initialising Python environment (first run downloads Python and installs packages)...");
            var sw = Stopwatch.StartNew();
            _module = await Task.Run(
                () => services.GetRequiredService<IPythonEnvironment>().Analyzer(), // imports librosa: a few seconds
                cancellationToken);
            logger.LogInformation("Python environment ready in {Elapsed:0.0}s", sw.Elapsed.TotalSeconds);
            return _module;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public void Dispose() => _initLock.Dispose();
}
