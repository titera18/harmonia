using System.Runtime.CompilerServices;
using Harmonia.Application.Abstractions;
using Harmonia.Application.Contracts;
using Harmonia.Domain.Analyses;
using Harmonia.Domain.Common;

namespace Harmonia.Application.UseCases;

/// <summary>Current state (and result, once finished) of an analysis.</summary>
public sealed class GetAnalysis(IAnalysisRepository repository)
{
    public async Task<Result<AnalysisView>> HandleAsync(AnalysisId id, CancellationToken cancellationToken) =>
        await repository.GetAsync(id, cancellationToken) is { } analysis
            ? AnalysisView.From(analysis)
            : AnalysisErrors.NotFound(id);
}

/// <summary>Streams the analysis state: the current view first, then every change until it finishes.</summary>
public sealed class WatchAnalysis(IAnalysisRepository repository, IAnalysisUpdates updates)
{
    public async Task<Result<IAsyncEnumerable<AnalysisView>>> HandleAsync(AnalysisId id, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(id, cancellationToken) is null) return AnalysisErrors.NotFound(id);
        return Result<IAsyncEnumerable<AnalysisView>>.Success(StreamAsync(id, cancellationToken));
    }

    private async IAsyncEnumerable<AnalysisView> StreamAsync(AnalysisId id, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Subscribe before reading the current state so no change can slip in between.
        using var subscription = updates.Subscribe(id);

        if (await repository.GetAsync(id, cancellationToken) is not { } analysis) yield break;
        var current = AnalysisView.From(analysis);
        yield return current;
        if (current.IsFinished) yield break;

        await foreach (var view in subscription.ReadAllAsync(cancellationToken))
        {
            yield return view;
            if (view.IsFinished) yield break;
        }
    }
}

/// <summary>Asks the worker to stop. Takes effect at the next stage boundary.</summary>
public sealed class CancelAnalysis(IAnalysisRepository repository, IAnalysisCancellation cancellation)
{
    public async Task<Result<AnalysisView>> HandleAsync(AnalysisId id, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(id, cancellationToken) is not { } analysis)
            return AnalysisErrors.NotFound(id);
        if (analysis.IsFinished)
            return AnalysisErrors.AlreadyFinished(id, analysis.Status);

        // The worker is the only writer of the aggregate; it records the cancellation.
        cancellation.Request(id);
        return AnalysisView.From(analysis);
    }
}

/// <summary>Removes finished analyses older than the retention period.</summary>
public sealed class PurgeExpiredAnalyses(
    IAnalysisRepository repository,
    Microsoft.Extensions.Options.IOptions<AnalysisOptions> options,
    TimeProvider time)
{
    public async Task<int> HandleAsync(CancellationToken cancellationToken)
    {
        var expired = await repository.ListExpiredAsync(time.GetUtcNow(), options.Value.Retention, cancellationToken);
        foreach (var analysis in expired)
        {
            await repository.RemoveAsync(analysis.Id, cancellationToken);
        }
        return expired.Count;
    }
}
