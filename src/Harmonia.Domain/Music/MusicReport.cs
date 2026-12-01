using Harmonia.Domain.Common;

namespace Harmonia.Domain.Music;

public sealed record Section(string Label, TimeRange Time, double RelativeEnergy, bool IsRepeated, bool LikelyChorus);

/// <summary>Sections of a song, labelled by similarity: equal letters sound alike.</summary>
public sealed record SongStructure(IReadOnlyList<Section> Sections)
{
    /// <summary>Compact form such as <c>ABACBB</c>.</summary>
    public string Form => string.Concat(Sections.Select(s => s.Label));
}

public sealed record AudioSummary(
    double DurationSeconds,
    int SampleRate,
    double MeanLoudnessDb,
    double DynamicRangeDb,
    double BrightnessHz,
    double ZeroCrossingRate);

/// <summary>Beat-synchronous energy per pitch class: <c>Rows[pitchClass][column]</c>.</summary>
public sealed record Chromagram
{
    public Chromagram(IReadOnlyList<float[]> rows)
    {
        if (rows.Count != 12)
            throw new DomainException($"A chromagram has 12 rows (one per pitch class), got {rows.Count}.");
        if (rows.Any(r => r.Length != rows[0].Length))
            throw new DomainException("All chromagram rows must have the same length.");
        Rows = rows;
    }

    public IReadOnlyList<float[]> Rows { get; }

    public int Columns => Rows[0].Length;
}

/// <summary>Everything the analysis found out about a recording.</summary>
public sealed record MusicReport(
    AudioSummary Summary,
    Tempo Tempo,
    MusicalKey Key,
    ChordProgression Chords,
    SongStructure Structure,
    Chromagram Chromagram);
