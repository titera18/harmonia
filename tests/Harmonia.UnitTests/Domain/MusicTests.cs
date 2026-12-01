using Harmonia.Domain.Analyses;
using Harmonia.Domain.Common;
using Harmonia.Domain.Music;

namespace Harmonia.UnitTests.Domain;

public sealed class AudioFileTests
{
    [Theory]
    [InlineData("song.mp3", AudioFormat.Mp3)]
    [InlineData("SONG.WAV", AudioFormat.Wav)]
    [InlineData("../../etc/evil.wav", AudioFormat.Wav)] // directories are stripped
    public void Accepts_allowed_formats(string name, AudioFormat expected)
    {
        var result = AudioFile.Create(name, 100, TestData.Policy);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value.Format);
        Assert.DoesNotContain("/", result.Value.FileName);
    }

    [Theory]
    [InlineData("notes.txt", 100, ErrorKind.Unsupported)]
    [InlineData("song.flac", 100, ErrorKind.Unsupported)] // valid format, but not allowed by this policy
    [InlineData("song.1", 100, ErrorKind.Unsupported)]
    [InlineData("song.wav", 0, ErrorKind.Validation)]
    [InlineData("", 100, ErrorKind.Validation)]
    [InlineData("song.wav", 11 * 1024 * 1024, ErrorKind.TooLarge)]
    public void Rejects_invalid_uploads(string name, long size, ErrorKind expected)
    {
        var result = AudioFile.Create(name, size, TestData.Policy);

        Assert.False(result.IsSuccess);
        Assert.Equal(expected, result.Error!.Kind);
    }
}

public sealed class ChordTests
{
    [Theory]
    [InlineData("E")]
    [InlineData("C#m")]
    [InlineData("A#")]
    [InlineData("N")]
    public void Parse_round_trips(string symbol) => Assert.Equal(symbol, Chord.Parse(symbol).ToString());

    [Fact]
    public void Tonic_chord_follows_mode()
    {
        Assert.Equal(Chord.Major(PitchClass.E), Chord.TonicOf(PitchClass.E, Mode.Major));
        Assert.Equal(Chord.Minor(PitchClass.E), Chord.TonicOf(PitchClass.E, Mode.Minor));
    }

    [Fact]
    public void Invalid_symbol_throws() => Assert.Throws<FormatException>(() => Chord.Parse("H7"));
}

public sealed class ChordProgressionTests
{
    [Fact]
    public void Vocabulary_ranks_chords_by_total_time_and_skips_no_chord()
    {
        var progression = new ChordProgression(ChordResolution.Beat,
        [
            new ChordSegment(Chord.None, new TimeRange(0, 10), 1),
            new ChordSegment(Chord.Major(PitchClass.E), new TimeRange(10, 12), 1),
            new ChordSegment(Chord.Major(PitchClass.A), new TimeRange(12, 15), 1),
            new ChordSegment(Chord.Major(PitchClass.E), new TimeRange(15, 17), 1),
        ]);

        Assert.Equal(["E", "A"], progression.Vocabulary.Select(c => c.ToString()));
        Assert.Equal(4, progression.TimeOn(Chord.Major(PitchClass.E)));
    }

    [Fact]
    public void Segments_must_be_chronological() =>
        Assert.Throws<DomainException>(() => new ChordProgression(ChordResolution.Beat,
        [
            new ChordSegment(Chord.Major(PitchClass.E), new TimeRange(5, 6), 1),
            new ChordSegment(Chord.Major(PitchClass.A), new TimeRange(1, 2), 1),
        ]));
}

public sealed class MusicInvariantTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(400)]
    public void Tempo_must_be_musical(double bpm) =>
        Assert.Throws<DomainException>(() => new Tempo(bpm, bpm, null, [], 0.5, []));

    [Fact]
    public void Ambiguous_key_cannot_claim_high_confidence() =>
        Assert.Throws<DomainException>(() => new MusicalKey(
            PitchClass.E, Mode.Minor, 0.75, 0.9, ModeSource.Ambiguous, [], new Dictionary<PitchClass, double>()));

    [Fact]
    public void Chromagram_needs_twelve_equal_rows()
    {
        Assert.Throws<DomainException>(() => new Chromagram([new float[3]]));
        Assert.Throws<DomainException>(() => new Chromagram(Enumerable.Range(0, 12).Select(i => new float[i]).ToArray()));
    }

    [Fact]
    public void Time_range_cannot_end_before_it_starts() =>
        Assert.Throws<DomainException>(() => new TimeRange(5, 4));

    [Fact]
    public void Structure_form_concatenates_labels()
    {
        var structure = new SongStructure(
        [
            new Section("A", new TimeRange(0, 1), 0.1, true, false),
            new Section("B", new TimeRange(1, 2), 0.9, false, false),
            new Section("A", new TimeRange(2, 3), 0.1, true, false),
        ]);
        Assert.Equal("ABA", structure.Form);
    }
}
