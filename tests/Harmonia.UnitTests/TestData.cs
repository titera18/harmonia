using Harmonia.Domain.Analyses;
using Harmonia.Domain.Music;

namespace Harmonia.UnitTests;

internal static class TestData
{
    public static readonly AudioPolicy Policy = new(10 * 1024 * 1024, new HashSet<AudioFormat> { AudioFormat.Wav, AudioFormat.Mp3 });

    public static AudioFile Audio(string name = "song.wav", long size = 1024) =>
        AudioFile.Create(name, size, Policy).Value;

    public static MusicReport Report() => new(
        new AudioSummary(16, 22050, -18.5, 12.3, 1800, 0.05),
        new Tempo(120, 120, null, [new TempoCandidate(60, 0.3), new TempoCandidate(120, 0.7)], 0.9, [0.5, 1.0]),
        new MusicalKey(PitchClass.A, Mode.Minor, 0.88, 0.6, ModeSource.Profile,
            [new KeyCandidate(PitchClass.C, Mode.Major, 0.71)],
            new Dictionary<PitchClass, double> { [PitchClass.A] = 1.0 }),
        new ChordProgression(ChordResolution.Beat,
        [
            new ChordSegment(Chord.Minor(PitchClass.A), new TimeRange(0, 4), 0.8),
            new ChordSegment(Chord.Minor(PitchClass.D), new TimeRange(4, 6), 0.7),
            new ChordSegment(Chord.Minor(PitchClass.A), new TimeRange(6, 8), 0.8),
        ]),
        new SongStructure([new Section("A", new TimeRange(0, 8), 0.7, false, false)]),
        new Chromagram(Enumerable.Range(0, 12).Select(_ => new[] { 0.1f, 0.2f }).ToArray()));
}
