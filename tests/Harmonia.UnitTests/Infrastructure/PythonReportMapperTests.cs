using Harmonia.Domain.Common;
using Harmonia.Domain.Music;
using Harmonia.Infrastructure.Python;

namespace Harmonia.UnitTests.Infrastructure;

/// <summary>Contract tests for the anti-corruption layer between analyzer.py and the domain.</summary>
public sealed class PythonReportMapperTests
{
    private const string Summary = """{"durationSeconds":345.3,"sampleRate":22050,"meanLoudnessDb":-20.3,"dynamicRangeDb":25.6,"brightnessHz":2091.5,"zeroCrossingRate":0.05}""";
    private const string Tempo = """{"bpm":78.3,"rawBpm":152.0,"octaveCorrection":"halved","candidates":[{"bpm":76.0,"strength":0.703},{"bpm":152.0,"strength":0.724}],"confidence":0.8,"beatCount":2,"beats":[0.5,1.27]}""";
    private const string Key = """{"tonic":"E","mode":"minor","label":"E minor","correlation":0.754,"confidence":0.35,"modeSource":"ambiguous","alternatives":[{"label":"E major","correlation":0.596},{"label":"C# minor","correlation":0.4}],"pitchClassProfile":{"E":1.0,"G#":0.37}}""";
    private const string Chords = """{"resolution":"beat","vocabulary":["E","A"],"segments":[{"chord":"N","start":0.0,"end":0.5,"confidence":0.9},{"chord":"E","start":0.5,"end":2.1,"confidence":0.8},{"chord":"A","start":2.1,"end":3.0,"confidence":0.7}]}""";
    private const string Structure = """{"form":"AB","sections":[{"label":"A","start":0.0,"end":23.5,"relativeEnergy":0.13,"isRepeated":false,"likelyChorus":false},{"label":"B","start":23.5,"end":76.0,"relativeEnergy":0.66,"isRepeated":true,"likelyChorus":true}]}""";

    private static float[][] Chroma(int rows = 12) => Enumerable.Range(0, rows).Select(_ => new[] { 0.5f }).ToArray();

    [Fact]
    public void Maps_python_output_into_the_domain_model()
    {
        var report = PythonReportMapper.ToReport(Summary, Tempo, Key, Chords, Structure, Chroma());

        Assert.Equal(78.3, report.Tempo.Bpm);
        Assert.True(report.Tempo.WasOctaveCorrected);
        Assert.Equal(PitchClass.E, report.Key.Tonic);
        Assert.Equal(ModeSource.Ambiguous, report.Key.ModeSource);
        Assert.Equal(new KeyCandidate(PitchClass.CSharp, Mode.Minor, 0.4), report.Key.Alternatives[1]);
        Assert.Equal(0.37, report.Key.PitchClassProfile[PitchClass.GSharp]);
        Assert.Equal(ChordResolution.Beat, report.Chords.Resolution);
        Assert.True(report.Chords.Segments[0].Chord.IsNone);
        Assert.Equal(["E", "A"], report.Chords.Vocabulary.Select(c => c.ToString()));
        Assert.Equal("AB", report.Structure.Form);
        Assert.Equal(1, report.Chromagram.Columns);
    }

    [Fact]
    public void Rejects_output_that_breaks_domain_invariants()
    {
        Assert.Throws<DomainException>(() => PythonReportMapper.ToReport(Summary, Tempo, Key, Chords, Structure, Chroma(rows: 11)));
        Assert.Throws<DomainException>(() => PythonReportMapper.ToReport(Summary, Tempo.Replace("78.3", "900"), Key, Chords, Structure, Chroma()));
        Assert.Throws<FormatException>(() => PythonReportMapper.ToReport(Summary, Tempo, Key, Chords.Replace("\"A\"", "\"H\""), Structure, Chroma()));
    }
}
