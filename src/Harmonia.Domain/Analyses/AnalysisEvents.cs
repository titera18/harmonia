using Harmonia.Domain.Common;

namespace Harmonia.Domain.Analyses;

public abstract record AnalysisEvent(AnalysisId AnalysisId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record AnalysisSubmitted(AnalysisId AnalysisId, DateTimeOffset OccurredAt)
    : AnalysisEvent(AnalysisId, OccurredAt);

public sealed record AnalysisStarted(AnalysisId AnalysisId, DateTimeOffset OccurredAt)
    : AnalysisEvent(AnalysisId, OccurredAt);

public sealed record AnalysisProgressed(AnalysisId AnalysisId, AnalysisStage Stage, int Progress, DateTimeOffset OccurredAt)
    : AnalysisEvent(AnalysisId, OccurredAt);

public sealed record AnalysisSucceeded(AnalysisId AnalysisId, DateTimeOffset OccurredAt)
    : AnalysisEvent(AnalysisId, OccurredAt);

public sealed record AnalysisFailed(AnalysisId AnalysisId, string Reason, DateTimeOffset OccurredAt)
    : AnalysisEvent(AnalysisId, OccurredAt);

public sealed record AnalysisCanceled(AnalysisId AnalysisId, string Reason, DateTimeOffset OccurredAt)
    : AnalysisEvent(AnalysisId, OccurredAt);
