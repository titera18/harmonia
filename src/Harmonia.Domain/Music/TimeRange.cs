using Harmonia.Domain.Common;

namespace Harmonia.Domain.Music;

/// <summary>A span of the recording, in seconds from the start.</summary>
public readonly record struct TimeRange
{
    public TimeRange(double start, double end)
    {
        if (start < 0 || end < start)
            throw new DomainException($"Invalid time range [{start}, {end}].");
        Start = start;
        End = end;
    }

    public double Start { get; }

    public double End { get; }

    public double Duration => End - Start;
}
