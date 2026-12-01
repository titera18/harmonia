using Harmonia.Domain.Common;

namespace Harmonia.Domain.Music;

public sealed record TempoCandidate(double Bpm, double Strength);

/// <summary>The pulse of a recording and where its beats fall.</summary>
public sealed record Tempo
{
    public const double MinBpm = 20;
    public const double MaxBpm = 300;

    public Tempo(
        double bpm,
        double rawBpm,
        string? octaveCorrection,
        IReadOnlyList<TempoCandidate> candidates,
        double confidence,
        IReadOnlyList<double> beats)
    {
        if (bpm is < MinBpm or > MaxBpm)
            throw new DomainException($"Tempo {bpm} BPM is outside [{MinBpm}, {MaxBpm}].");
        if (confidence is < 0 or > 1)
            throw new DomainException("Tempo confidence must be between 0 and 1.");

        Bpm = bpm;
        RawBpm = rawBpm;
        OctaveCorrection = octaveCorrection;
        Candidates = candidates;
        Confidence = confidence;
        Beats = beats;
    }

    public double Bpm { get; }

    /// <summary>What the beat tracker reported before half/double-tempo correction.</summary>
    public double RawBpm { get; }

    /// <summary>Why the tempo was halved or doubled; null when it was left untouched.</summary>
    public string? OctaveCorrection { get; }

    public IReadOnlyList<TempoCandidate> Candidates { get; }

    public double Confidence { get; }

    /// <summary>Beat positions in seconds.</summary>
    public IReadOnlyList<double> Beats { get; }

    public bool WasOctaveCorrected => OctaveCorrection is not null;
}
