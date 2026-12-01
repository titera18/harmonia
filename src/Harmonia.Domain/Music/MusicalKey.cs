using Harmonia.Domain.Common;

namespace Harmonia.Domain.Music;

/// <summary>How the major/minor decision was made.</summary>
public enum ModeSource
{
    /// <summary>Best correlation of the pitch-class profile with the key profiles.</summary>
    Profile,

    /// <summary>Settled by which tonic triad the chord track plays longer.</summary>
    TonicChord,

    /// <summary>Both tonic triads are played about equally (modal mixture); confidence is capped.</summary>
    Ambiguous,
}

public sealed record KeyCandidate(PitchClass Tonic, Mode Mode, double Correlation)
{
    public string Label => $"{Tonic.Symbol()} {Mode.Label()}";
}

/// <summary>The tonal centre of a recording, e.g. "E minor".</summary>
public sealed record MusicalKey
{
    public MusicalKey(
        PitchClass tonic,
        Mode mode,
        double correlation,
        double confidence,
        ModeSource modeSource,
        IReadOnlyList<KeyCandidate> alternatives,
        IReadOnlyDictionary<PitchClass, double> pitchClassProfile)
    {
        if (confidence is < 0 or > 1)
            throw new DomainException("Key confidence must be between 0 and 1.");
        if (modeSource == ModeSource.Ambiguous && confidence > 0.5)
            throw new DomainException("An ambiguous mode cannot be reported with high confidence.");

        Tonic = tonic;
        Mode = mode;
        Correlation = correlation;
        Confidence = confidence;
        ModeSource = modeSource;
        Alternatives = alternatives;
        PitchClassProfile = pitchClassProfile;
    }

    public PitchClass Tonic { get; }

    public Mode Mode { get; }

    public double Correlation { get; }

    public double Confidence { get; }

    public ModeSource ModeSource { get; }

    public IReadOnlyList<KeyCandidate> Alternatives { get; }

    /// <summary>Relative energy of each pitch class across the recording (max = 1).</summary>
    public IReadOnlyDictionary<PitchClass, double> PitchClassProfile { get; }

    public string Label => $"{Tonic.Symbol()} {Mode.Label()}";

    public Chord TonicChord => Chord.TonicOf(Tonic, Mode);
}
