namespace Harmonia.Domain.Music;

/// <summary>One of the 12 notes of the chromatic scale, independent of octave.</summary>
public enum PitchClass
{
    C, CSharp, D, DSharp, E, F, FSharp, G, GSharp, A, ASharp, B,
}

public enum Mode
{
    Major,
    Minor,
}

public static class PitchClassExtensions
{
    private static readonly string[] Names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];

    public static IReadOnlyList<PitchClass> All { get; } = Enum.GetValues<PitchClass>();

    public static string Symbol(this PitchClass pitchClass) => Names[(int)pitchClass];

    public static PitchClass ParsePitchClass(string symbol) =>
        TryParsePitchClass(symbol, out var pitchClass)
            ? pitchClass
            : throw new FormatException($"'{symbol}' is not a pitch class (expected C, C#, D … B).");

    public static bool TryParsePitchClass(string symbol, out PitchClass pitchClass)
    {
        var index = Array.IndexOf(Names, symbol);
        pitchClass = index >= 0 ? (PitchClass)index : default;
        return index >= 0;
    }

    public static string Label(this Mode mode) => mode == Mode.Major ? "major" : "minor";

    public static Mode ParseMode(string value) => value.ToLowerInvariant() switch
    {
        "major" => Mode.Major,
        "minor" => Mode.Minor,
        _ => throw new FormatException($"'{value}' is not a mode (expected major or minor)."),
    };
}
