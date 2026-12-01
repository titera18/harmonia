using Harmonia.Application.Abstractions;
using Harmonia.Application.Contracts;
using Harmonia.Domain.Analyses;
using Harmonia.Domain.Common;
using Microsoft.Extensions.Options;

namespace Harmonia.Application.UseCases;

public sealed record SubmitAnalysisCommand(string? FileName, long SizeBytes, Stream Content);

/// <summary>Validates an upload, stores it and queues it for analysis.</summary>
public sealed class SubmitAnalysis(
    IAnalysisRepository repository,
    IAudioStorage storage,
    IAnalysisBacklog queue,
    IDomainEventPublisher events,
    IOptions<AnalysisOptions> options,
    TimeProvider time)
{
    public async Task<Result<AnalysisView>> HandleAsync(SubmitAnalysisCommand command, CancellationToken cancellationToken)
    {
        var audio = AudioFile.Create(command.FileName, command.SizeBytes, options.Value.ToAudioPolicy());
        if (!audio.IsSuccess) return audio.Error!;

        var analysis = Analysis.Submit(audio.Value, time.GetUtcNow());
        await storage.SaveAsync(analysis.Id, analysis.Audio.Format, command.Content, cancellationToken);
        await repository.AddAsync(analysis, cancellationToken);

        if (!queue.TryEnqueue(analysis.Id))
        {
            await repository.RemoveAsync(analysis.Id, cancellationToken);
            storage.Delete(analysis.Id, analysis.Audio.Format);
            return ApplicationErrors.QueueFull;
        }

        await events.PublishAsync(analysis.DequeueEvents(), cancellationToken);
        return AnalysisView.From(analysis);
    }
}
