namespace Harmonia.Api.Analysis;

/// <summary>
/// Runs the analysis pipeline stage by stage so callers can report progress and
/// cancel between stages. A single Python call cannot be interrupted mid-way.
/// </summary>
public interface IMusicAnalyzer
{
    bool IsReady { get; }

    /// <summary>Initialises the runtime (downloads Python and installs packages on first run).</summary>
    Task WarmUpAsync(CancellationToken cancellationToken);

    Task<AnalysisResult> AnalyzeAsync(
        string jobId,
        string audioPath,
        IProgress<AnalysisProgress> progress,
        CancellationToken cancellationToken);
}

public sealed record AnalysisProgress(string Stage, int Percent);
