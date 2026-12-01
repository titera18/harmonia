using System.Text.Json;
using Harmonia.Domain.Music;

namespace Harmonia.Infrastructure.Python;

/// <summary>
/// Anti-corruption layer: translates the JSON emitted by <c>analyzer.py</c> into domain
/// objects. Domain invariants (tempo range, 12 chroma rows, ordered segments…) are
/// enforced on the way in, so malformed Python output fails loudly here.
/// </summary>
internal static class PythonReportMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static MusicReport ToReport(
        string summaryJson,
        string tempoJson,
        string keyJson,
        string chordsJson,
        string structureJson,
        float[][] chromagramRows) => new(
            ToSummary(Parse<PySummary>(summaryJson)),
            ToTempo(Parse<PyTempo>(tempoJson)),
            ToKey(Parse<PyKey>(keyJson)),
            ToChords(Parse<PyChords>(chordsJson)),
            ToStructure(Parse<PyStructure>(structureJson)),
            new Chromagram(chromagramRows));

    internal static AudioSummary ToSummary(PySummary s) =>
        new(s.DurationSeconds, s.SampleRate, s.MeanLoudnessDb, s.DynamicRangeDb, s.BrightnessHz, s.ZeroCrossingRate);

    internal static Tempo ToTempo(PyTempo t) => new(
        t.Bpm,
        t.RawBpm,
        t.OctaveCorrection,
        t.Candidates.Select(c => new TempoCandidate(c.Bpm, c.Strength)).ToArray(),
        t.Confidence,
        t.Beats);

    internal static MusicalKey ToKey(PyKey k) => new(
        PitchClassExtensions.ParsePitchClass(k.Tonic),
        PitchClassExtensions.ParseMode(k.Mode),
        k.Correlation,
        k.Confidence,
        Enum.Parse<ModeSource>(k.ModeSource, ignoreCase: true),
        k.Alternatives.Select(ToCandidate).ToArray(),
        k.PitchClassProfile.ToDictionary(p => PitchClassExtensions.ParsePitchClass(p.Key), p => p.Value));

    internal static ChordProgression ToChords(PyChords c) => new(
        Enum.Parse<ChordResolution>(c.Resolution, ignoreCase: true),
        c.Segments.Select(s => new ChordSegment(Chord.Parse(s.Chord), new TimeRange(s.Start, s.End), s.Confidence)).ToArray());

    internal static SongStructure ToStructure(PyStructure s) => new(
        s.Sections.Select(x => new Section(x.Label, new TimeRange(x.Start, x.End), x.RelativeEnergy, x.IsRepeated, x.LikelyChorus)).ToArray());

    /// <summary>Python labels alternatives as "E major" / "C# minor".</summary>
    private static KeyCandidate ToCandidate(PyKeyAlternative a)
    {
        var parts = a.Label.Split(' ', 2);
        return new KeyCandidate(PitchClassExtensions.ParsePitchClass(parts[0]), PitchClassExtensions.ParseMode(parts[1]), a.Correlation);
    }

    private static T Parse<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Json)
        ?? throw new InvalidOperationException($"analyzer.py returned null for {typeof(T).Name}.");

    // Wire format of analyzer.py (camelCase JSON). Kept private to the adapter.
    internal sealed record PySummary(double DurationSeconds, int SampleRate, double MeanLoudnessDb, double DynamicRangeDb, double BrightnessHz, double ZeroCrossingRate);

    internal sealed record PyTempoCandidate(double Bpm, double Strength);

    internal sealed record PyTempo(double Bpm, double RawBpm, string? OctaveCorrection, PyTempoCandidate[] Candidates, double Confidence, double[] Beats);

    internal sealed record PyKeyAlternative(string Label, double Correlation);

    internal sealed record PyKey(string Tonic, string Mode, double Correlation, double Confidence, string ModeSource, PyKeyAlternative[] Alternatives, Dictionary<string, double> PitchClassProfile);

    internal sealed record PyChordSegment(string Chord, double Start, double End, double Confidence);

    internal sealed record PyChords(string Resolution, PyChordSegment[] Segments);

    internal sealed record PySection(string Label, double Start, double End, double RelativeEnergy, bool IsRepeated, bool LikelyChorus);

    internal sealed record PyStructure(PySection[] Sections);
}
