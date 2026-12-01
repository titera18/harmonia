using System.Text.Json;
using System.Text.Json.Serialization;
using Harmonia.Domain.Analyses;
using Harmonia.Domain.Music;

namespace Harmonia.Application.Contracts;

// Read model returned by the use cases and serialised by the API. Plain strings and
// numbers only, so the domain can evolve without breaking the public JSON contract.

public sealed record AnalysisView(
    Guid Id,
    string FileName,
    string Status,
    string? Stage,
    int Progress,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Error,
    MusicReportView? Result)
{
    [JsonIgnore]
    public bool IsFinished => Status is nameof(AnalysisStatus.Succeeded) or nameof(AnalysisStatus.Failed) or nameof(AnalysisStatus.Canceled);

    public static AnalysisView From(Analysis analysis)
    {
        var state = analysis.State; // one consistent snapshot
        return new AnalysisView(
            analysis.Id.Value,
            analysis.Audio.FileName,
            state.Status.ToString(),
            state.Stage?.Name(),
            state.Progress,
            state.CreatedAt,
            state.StartedAt,
            state.CompletedAt,
            state.Failure,
            state.Report is { } report ? MusicReportView.From(report) : null);
    }
}

public sealed record MusicReportView(
    SummaryView Summary,
    TempoView Tempo,
    KeyView Key,
    ChordsView Chords,
    StructureView Structure,
    ChromagramView Chromagram)
{
    public static MusicReportView From(MusicReport r) => new(
        new SummaryView(r.Summary.DurationSeconds, r.Summary.SampleRate, r.Summary.MeanLoudnessDb,
            r.Summary.DynamicRangeDb, r.Summary.BrightnessHz, r.Summary.ZeroCrossingRate),
        new TempoView(r.Tempo.Bpm, r.Tempo.RawBpm, r.Tempo.OctaveCorrection,
            r.Tempo.Candidates.Select(c => new TempoCandidateView(c.Bpm, c.Strength)).ToArray(),
            r.Tempo.Confidence, r.Tempo.Beats.Count, r.Tempo.Beats),
        new KeyView(r.Key.Tonic.Symbol(), r.Key.Mode.Label(), r.Key.Label, r.Key.Correlation, r.Key.Confidence,
            JsonNamingPolicy.CamelCase.ConvertName(r.Key.ModeSource.ToString()),
            r.Key.Alternatives.Select(a => new KeyAlternativeView(a.Label, a.Correlation)).ToArray(),
            r.Key.PitchClassProfile.ToDictionary(p => p.Key.Symbol(), p => p.Value)),
        new ChordsView(r.Chords.Resolution.ToString().ToLowerInvariant(),
            r.Chords.Vocabulary.Select(c => c.ToString()).ToArray(),
            r.Chords.Segments.Select(s => new ChordSegmentView(s.Chord.ToString(), s.Time.Start, s.Time.End, s.Confidence)).ToArray()),
        new StructureView(r.Structure.Form,
            r.Structure.Sections.Select(s => new SectionView(s.Label, s.Time.Start, s.Time.End, s.RelativeEnergy, s.IsRepeated, s.LikelyChorus)).ToArray()),
        new ChromagramView(PitchClassExtensions.All.Select(p => p.Symbol()).ToArray(), r.Chromagram.Rows));
}

public sealed record SummaryView(double DurationSeconds, int SampleRate, double MeanLoudnessDb, double DynamicRangeDb, double BrightnessHz, double ZeroCrossingRate);

public sealed record TempoCandidateView(double Bpm, double Strength);

public sealed record TempoView(double Bpm, double RawBpm, string? OctaveCorrection, IReadOnlyList<TempoCandidateView> Candidates, double Confidence, int BeatCount, IReadOnlyList<double> Beats);

public sealed record KeyAlternativeView(string Label, double Correlation);

public sealed record KeyView(string Tonic, string Mode, string Label, double Correlation, double Confidence, string ModeSource, IReadOnlyList<KeyAlternativeView> Alternatives, IReadOnlyDictionary<string, double> PitchClassProfile);

public sealed record ChordSegmentView(string Chord, double Start, double End, double Confidence);

public sealed record ChordsView(string Resolution, IReadOnlyList<string> Vocabulary, IReadOnlyList<ChordSegmentView> Segments);

public sealed record SectionView(string Label, double Start, double End, double RelativeEnergy, bool IsRepeated, bool LikelyChorus);

public sealed record StructureView(string Form, IReadOnlyList<SectionView> Sections);

public sealed record ChromagramView(IReadOnlyList<string> PitchClasses, IReadOnlyList<float[]> Rows);
