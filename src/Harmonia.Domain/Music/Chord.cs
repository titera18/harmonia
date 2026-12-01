namespace Harmonia.Domain.Music;

public enum ChordQuality
{
    Major,
    Minor,
}

/// <summary>
/// A triad (root + quality) or "no chord" (<see cref="None"/>, written <c>N</c>).
/// Only major and minor triads are modelled: extensions such as A2 or Cmaj7 are
/// recognised as their underlying triad.
/// </summary>
public readonly record struct Chord
{
    private Chord(PitchClass root, ChordQuality quality, bool isNone)
    {
        Root = root;
        Quality = quality;
        IsNone = isNone;
    }

    public static Chord None { get; } = new(default, default, isNone: true);

    public PitchClass Root { get; }

    public ChordQuality Quality { get; }

    public bool IsNone { get; }

    public static Chord Major(PitchClass root) => new(root, ChordQuality.Major, isNone: false);

    public static Chord Minor(PitchClass root) => new(root, ChordQuality.Minor, isNone: false);

    /// <summary>The triad built on a key's tonic, e.g. E major → E, E minor → Em.</summary>
    public static Chord TonicOf(PitchClass tonic, Mode mode) =>
        mode == Mode.Major ? Major(tonic) : Minor(tonic);

    /// <summary>Parses symbols such as <c>E</c>, <c>C#m</c> or <c>N</c>.</summary>
    public static Chord Parse(string symbol)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        if (symbol == "N") return None;

        var minor = symbol.EndsWith('m');
        var root = PitchClassExtensions.ParsePitchClass(minor ? symbol[..^1] : symbol);
        return minor ? Minor(root) : Major(root);
    }

    public override string ToString() =>
        IsNone ? "N" : Root.Symbol() + (Quality == ChordQuality.Minor ? "m" : "");
}
