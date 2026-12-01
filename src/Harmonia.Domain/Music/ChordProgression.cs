using Harmonia.Domain.Common;

namespace Harmonia.Domain.Music;

/// <summary>"beat" when one chord was decided per beat, "frame" as a fallback with no beat grid.</summary>
public enum ChordResolution
{
    Beat,
    Frame,
}

public sealed record ChordSegment(Chord Chord, TimeRange Time, double Confidence);

/// <summary>The chords of a recording over time.</summary>
public sealed class ChordProgression
{
    public ChordProgression(ChordResolution resolution, IReadOnlyList<ChordSegment> segments)
    {
        for (var i = 1; i < segments.Count; i++)
        {
            if (segments[i].Time.Start < segments[i - 1].Time.Start)
                throw new DomainException("Chord segments must be in chronological order.");
        }

        Resolution = resolution;
        Segments = segments;
        Vocabulary = segments
            .Where(s => !s.Chord.IsNone)
            .GroupBy(s => s.Chord)
            .OrderByDescending(g => g.Sum(s => s.Time.Duration))
            .Select(g => g.Key)
            .ToArray();
    }

    public ChordResolution Resolution { get; }

    public IReadOnlyList<ChordSegment> Segments { get; }

    /// <summary>Distinct chords, most played (by total time) first. Excludes "no chord".</summary>
    public IReadOnlyList<Chord> Vocabulary { get; }

    /// <summary>Total seconds during which <paramref name="chord"/> sounds.</summary>
    public double TimeOn(Chord chord) => Segments.Where(s => s.Chord == chord).Sum(s => s.Time.Duration);
}
