using Harmonia.Domain.Common;

namespace Harmonia.Domain.Analyses;

public static class AnalysisErrors
{
    public static readonly Error MissingFileName =
        new("audio.file_name_missing", "The uploaded file has no name.", ErrorKind.Validation);

    public static readonly Error EmptyFile =
        new("audio.empty", "The uploaded file has no content.", ErrorKind.Validation);

    public static Error UnsupportedFormat(IEnumerable<AudioFormat> allowed) =>
        new("audio.unsupported_format",
            $"Allowed extensions: {string.Join(", ", allowed.Select(f => f.Extension()))}.",
            ErrorKind.Unsupported);

    public static Error FileTooLarge(long maxBytes) =>
        new("audio.too_large", $"Maximum size is {maxBytes / (1024 * 1024)} MB.", ErrorKind.TooLarge);

    public static Error NotFound(AnalysisId id) =>
        new("analysis.not_found", $"Analysis {id} does not exist or has expired.", ErrorKind.NotFound);

    public static Error AlreadyFinished(AnalysisId id, AnalysisStatus status) =>
        new("analysis.already_finished", $"Analysis {id} already finished ({status}).", ErrorKind.Conflict);
}
