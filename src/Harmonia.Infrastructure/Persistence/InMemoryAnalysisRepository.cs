using System.Collections.Concurrent;
using Harmonia.Domain.Analyses;

namespace Harmonia.Infrastructure.Persistence;

/// <summary>
/// Process-local store. Good enough for a single instance; to scale out, implement
/// <see cref="IAnalysisRepository"/> on Redis or a database without touching the use cases.
/// </summary>
internal sealed class InMemoryAnalysisRepository : IAnalysisRepository
{
    private readonly ConcurrentDictionary<AnalysisId, Analysis> _analyses = new();

    public Task AddAsync(Analysis analysis, CancellationToken cancellationToken)
    {
        if (!_analyses.TryAdd(analysis.Id, analysis))
            throw new InvalidOperationException($"Analysis {analysis.Id} already exists.");
        return Task.CompletedTask;
    }

    public Task<Analysis?> GetAsync(AnalysisId id, CancellationToken cancellationToken) =>
        Task.FromResult(_analyses.GetValueOrDefault(id));

    // The aggregate instance is the stored object, so changes are already visible.
    public Task SaveAsync(Analysis analysis, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task RemoveAsync(AnalysisId id, CancellationToken cancellationToken)
    {
        _analyses.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Analysis>> ListExpiredAsync(DateTimeOffset now, TimeSpan retention, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Analysis>>(_analyses.Values.Where(a => a.IsExpired(now, retention)).ToArray());
}
