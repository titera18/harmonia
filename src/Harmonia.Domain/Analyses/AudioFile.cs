using Harmonia.Domain.Common;

namespace Harmonia.Domain.Analyses;

public enum AudioFormat
{
    Wav,
    Mp3,
    Flac,
    Ogg,
}

public static class AudioFormatExtensions
{
    public static string Extension(this AudioFormat format) => "." + format.ToString().ToLowerInvariant();

    public static bool TryParseExtension(string? extension, out AudioFormat format) =>
        Enum.TryParse(extension?.TrimStart('.'), ignoreCase: true, out format)
        && Enum.IsDefined(format)
        && !int.TryParse(extension?.TrimStart('.'), out _); // reject numeric "extensions" like ".1"
}

/// <summary>What uploads are accepted.</summary>
public sealed record AudioPolicy(long MaxSizeBytes, IReadOnlySet<AudioFormat> AllowedFormats);

/// <summary>An uploaded recording, as described by the client. Never trusted as a path.</summary>
public sealed record AudioFile
{
    private AudioFile(string fileName, AudioFormat format, long sizeBytes)
    {
        FileName = fileName;
        Format = format;
        SizeBytes = sizeBytes;
    }

    /// <summary>Display name only: directory parts supplied by the client are stripped.</summary>
    public string FileName { get; }

    public AudioFormat Format { get; }

    public long SizeBytes { get; }

    public static Result<AudioFile> Create(string? fileName, long sizeBytes, AudioPolicy policy)
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name))
            return AnalysisErrors.MissingFileName;

        if (sizeBytes <= 0)
            return AnalysisErrors.EmptyFile;

        if (!AudioFormatExtensions.TryParseExtension(Path.GetExtension(name), out var format)
            || !policy.AllowedFormats.Contains(format))
            return AnalysisErrors.UnsupportedFormat(policy.AllowedFormats);

        if (sizeBytes > policy.MaxSizeBytes)
            return AnalysisErrors.FileTooLarge(policy.MaxSizeBytes);

        return new AudioFile(name, format, sizeBytes);
    }
}
