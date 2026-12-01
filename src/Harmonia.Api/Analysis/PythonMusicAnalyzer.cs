using System.Diagnostics;
using System.Text.Json;
using CSnakes.Runtime;
using CSnakes.Runtime.Python;
using Microsoft.Extensions.Options;

namespace Harmonia.Api.Analysis;

/// <summary>
/// Calls <c>python/analyzer.py</c> through the wrapper CSnakes generates at build time
/// (<see cref="IAnalyzer"/>). Python runs in-process; no HTTP hop, no subprocess.
/// </summary>
internal sealed class PythonMusicAnalyzer(
    IServiceProvider services,
    IOptions<AnalysisOptions> options,
    ILogger<PythonMusicAnalyzer> logger) : IMusicAnalyzer
{
    private static readonly ActivitySource Activity = new("Harmonia.Analysis");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] PitchClasses = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile IAnalyzer? _module;

    public bool IsReady => _module is not null;

    public async Task WarmUpAsync(CancellationToken cancellationToken) => await GetModuleAsync(cancellationToken);

    public async Task<AnalysisResult> AnalyzeAsync(
        string jobId,
        string audioPath,
        IProgress<AnalysisProgress> progress,
        CancellationToken cancellationToken)
    {
        var py = await GetModuleAsync(cancellationToken);
        var opts = options.Value;

        try
        {
            await Stage("decoding", 5, () => py.Load(jobId, audioPath, opts.MaxAudioSeconds));
            // Order matters: chords use the beat grid, key uses the chords to settle major/minor.
            var tempo = await JsonStage<TempoResult>("tempo", 35, () => py.Tempo(jobId));
            var chords = await JsonStage<ChordsResult>("chords", 45, () => py.Chords(jobId));
            var key = await JsonStage<KeyResult>("key", 55, () => py.Key(jobId));
            var structure = await JsonStage<StructureResult>("structure", 75, () => py.Structure(jobId));
            var summary = await JsonStage<SummaryResult>("summary", 90, () => py.Summary(jobId));
            var chroma = await Stage("chromagram", 95, () => ReadChromagram(py, jobId, opts.ChromagramMaxColumns));

            return new AnalysisResult(summary, tempo, key, chords, structure, chroma);
        }
        finally
        {
            // Never leave decoded audio in the Python process, even on failure/cancel.
            py.Release(jobId);
        }

        async Task<T> JsonStage<T>(string name, int percent, Func<string> call)
        {
            var json = await Stage(name, percent, call);
            return JsonSerializer.Deserialize<T>(json, Json)
                ?? throw new InvalidOperationException($"Stage '{name}' returned null.");
        }

        async Task<T> Stage<T>(string name, int percent, Func<T> call)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(new AnalysisProgress(name, percent));
            using var activity = Activity.StartActivity($"python.{name}");
            activity?.SetTag("job.id", jobId);
            var sw = Stopwatch.StartNew();
            // Python calls are synchronous and hold the GIL: keep them off request threads.
            var result = await Task.Run(call, CancellationToken.None);
            logger.LogDebug("Job {JobId} stage {Stage} took {Elapsed} ms", jobId, name, sw.ElapsedMilliseconds);
            return result;
        }
    }

    /// <summary>
    /// Reads the NumPy float32 matrix through the Python buffer protocol: the span points
    /// straight at NumPy's memory, and we copy once into managed rows.
    /// </summary>
    private static Chromagram ReadChromagram(IAnalyzer py, string jobId, int maxColumns)
    {
        using var buffer = py.Chromagram(jobId, maxColumns);
        var span = buffer.AsFloatReadOnlySpan2D();
        var rows = new float[span.Height][];
        for (var r = 0; r < span.Height; r++)
        {
            rows[r] = span.GetRowSpan(r).ToArray();
        }
        return new Chromagram(PitchClasses, rows);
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
            _module = await Task.Run(() =>
            {
                var env = services.GetRequiredService<IPythonEnvironment>();
                return env.Analyzer(); // imports librosa/numpy: a few seconds
            }, cancellationToken);
            logger.LogInformation("Python environment ready in {Elapsed:0.0}s", sw.Elapsed.TotalSeconds);
            return _module;
        }
        finally
        {
            _initLock.Release();
        }
    }
}
