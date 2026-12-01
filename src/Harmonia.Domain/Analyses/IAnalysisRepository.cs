namespace Harmonia.Domain.Analyses;

public interface IAnalysisRepository
{
    Task AddAsync(Analysis analysis, CancellationToken cancellationToken);

    Task<Analysis?> GetAsync(AnalysisId id, CancellationToken cancellationToken);

    /// <summary>Persists changes made to a loaded aggregate.</summary>
    Task SaveAsync(Analysis analysis, CancellationToken cancellationToken);

    Task RemoveAsync(AnalysisId id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Analysis>> ListExpiredAsync(DateTimeOffset now, TimeSpan retention, CancellationToken cancellationToken);
}
