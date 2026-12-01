namespace Harmonia.Domain.Analyses;

public enum AnalysisStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Canceled,
}

/// <summary>
/// Pipeline stages, in the order they must run: chords need the beat grid from
/// <see cref="Tempo"/>, and <see cref="Key"/> uses the chords to settle major vs minor.
/// </summary>
public enum AnalysisStage
{
    Decoding,
    Tempo,
    Chords,
    Key,
    Structure,
    Summary,
    Chromagram,
}

public static class AnalysisStageExtensions
{
    public static IReadOnlyList<AnalysisStage> Pipeline { get; } = Enum.GetValues<AnalysisStage>();

    /// <summary>Progress reported when the stage starts (roughly proportional to its cost).</summary>
    public static int StartPercent(this AnalysisStage stage) => stage switch
    {
        AnalysisStage.Decoding => 5,
        AnalysisStage.Tempo => 35,
        AnalysisStage.Chords => 45,
        AnalysisStage.Key => 55,
        AnalysisStage.Structure => 75,
        AnalysisStage.Summary => 90,
        AnalysisStage.Chromagram => 95,
        _ => throw new ArgumentOutOfRangeException(nameof(stage)),
    };

    public static string Name(this AnalysisStage stage) => stage.ToString().ToLowerInvariant();

    public static bool IsTerminal(this AnalysisStatus status) =>
        status is AnalysisStatus.Succeeded or AnalysisStatus.Failed or AnalysisStatus.Canceled;
}
