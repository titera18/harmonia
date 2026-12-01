namespace Harmonia.Domain.Analyses;

/// <summary>Strongly typed identity; time-ordered (UUIDv7) so ids sort by creation.</summary>
public readonly record struct AnalysisId(Guid Value)
{
    public static AnalysisId New() => new(Guid.CreateVersion7());

    public override string ToString() => Value.ToString();
}
