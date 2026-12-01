namespace Harmonia.Api.Analysis;

public sealed record TempoResult(double Bpm, double Confidence, int BeatCount, IReadOnlyList<double> Beats);

public sealed record KeyAlternative(string Label, double Correlation);

public sealed record KeyResult(
    string Tonic,
    string Mode,
    string Label,
    double Correlation,
    double Confidence,
    IReadOnlyList<KeyAlternative> Alternatives,
    IReadOnlyDictionary<string, double> PitchClassProfile);

public sealed record ChordSegment(string Chord, double Start, double End, double Confidence);

public sealed record ChordsResult(IReadOnlyList<string> Vocabulary, IReadOnlyList<ChordSegment> Segments);

public sealed record Section(
    string Label,
    double Start,
    double End,
    double RelativeEnergy,
    bool IsRepeated,
    bool LikelyChorus);

public sealed record StructureResult(string Form, IReadOnlyList<Section> Sections);

public sealed record SummaryResult(
    double DurationSeconds,
    int SampleRate,
    double MeanLoudnessDb,
    double DynamicRangeDb,
    double BrightnessHz,
    double ZeroCrossingRate);

/// <summary>Beat-synchronous chroma energy: <c>Rows[pitchClass][column]</c>, 12 rows.</summary>
public sealed record Chromagram(IReadOnlyList<string> PitchClasses, IReadOnlyList<float[]> Rows);

public sealed record AnalysisResult(
    SummaryResult Summary,
    TempoResult Tempo,
    KeyResult Key,
    ChordsResult Chords,
    StructureResult Structure,
    Chromagram Chromagram);
