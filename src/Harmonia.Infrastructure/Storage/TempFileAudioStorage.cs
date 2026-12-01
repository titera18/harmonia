using Harmonia.Application.Abstractions;
using Harmonia.Domain.Analyses;
using Microsoft.Extensions.Logging;

namespace Harmonia.Infrastructure.Storage;

/// <summary>Keeps uploads in the temp folder only while they are analysed.</summary>
internal sealed class TempFileAudioStorage(ILogger<TempFileAudioStorage> logger) : IAudioStorage
{
    private readonly string _directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), "harmonia")).FullName;

    public async Task SaveAsync(AnalysisId id, AudioFormat format, Stream content, CancellationToken cancellationToken)
    {
        await using var target = File.Create(Locate(id, format));
        await content.CopyToAsync(target, cancellationToken);
    }

    // The path is derived from the id only: the client's file name never touches the file system.
    public string Locate(AnalysisId id, AudioFormat format) =>
        Path.Join(_directory, id.Value.ToString("N") + format.Extension());

    public void Delete(AnalysisId id, AudioFormat format)
    {
        try
        {
            File.Delete(Locate(id, format));
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not delete audio for analysis {AnalysisId}", id);
        }
    }
}
