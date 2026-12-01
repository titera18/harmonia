using Harmonia.Domain.Common;
using Harmonia.Domain.Music;

namespace Harmonia.Domain.Analyses;

/// <summary>
/// Aggregate root: one recording submitted for analysis and its lifecycle.
/// <code>
/// Queued ──Start──▶ Running ──Complete──▶ Succeeded
///   │                 ├──────Fail──────▶ Failed
///   └──Cancel─────────┴─────Cancel─────▶ Canceled
/// </code>
/// State lives in one immutable <see cref="AnalysisState"/> swapped atomically, so a
/// reader on another thread always sees a consistent snapshot while the single
/// writer (the worker processing the job) moves it forward.
/// </summary>
public sealed class Analysis : AggregateRoot<AnalysisId>
{
    private volatile AnalysisState _state;

    private Analysis(AnalysisId id, AudioFile audio, DateTimeOffset createdAt)
        : base(id)
    {
        Audio = audio;
        _state = new AnalysisState(AnalysisStatus.Queued, null, 0, createdAt, null, null, null, null);
    }

    public AudioFile Audio { get; }

    /// <summary>Consistent point-in-time view of the mutable part of the aggregate.</summary>
    public AnalysisState State => _state;

    public AnalysisStatus Status => _state.Status;

    public bool IsFinished => _state.Status.IsTerminal();

    public static Analysis Submit(AudioFile audio, DateTimeOffset now)
    {
        var analysis = new Analysis(AnalysisId.New(), audio, now);
        analysis.Raise(new AnalysisSubmitted(analysis.Id, now));
        return analysis;
    }

    public void Start(DateTimeOffset now)
    {
        EnsureStatus(AnalysisStatus.Queued, "start");
        _state = _state with { Status = AnalysisStatus.Running, StartedAt = now };
        Raise(new AnalysisStarted(Id, now));
    }

    /// <summary>Moves to the next pipeline stage. Stages never go backwards; progress never decreases.</summary>
    public void Advance(AnalysisStage stage, DateTimeOffset now)
    {
        EnsureStatus(AnalysisStatus.Running, "advance");
        if (_state.Stage is { } current && stage < current)
            throw new DomainException($"Cannot go back from stage {current} to {stage}.");

        var progress = Math.Max(_state.Progress, stage.StartPercent());
        _state = _state with { Stage = stage, Progress = progress };
        Raise(new AnalysisProgressed(Id, stage, progress, now));
    }

    public void Complete(MusicReport report, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(report);
        EnsureStatus(AnalysisStatus.Running, "complete");
        _state = _state with { Status = AnalysisStatus.Succeeded, Progress = 100, Report = report, CompletedAt = now };
        Raise(new AnalysisSucceeded(Id, now));
    }

    public void Fail(string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        EnsureStatus(AnalysisStatus.Running, "fail");
        _state = _state with { Status = AnalysisStatus.Failed, Failure = reason, CompletedAt = now };
        Raise(new AnalysisFailed(Id, reason, now));
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (IsFinished)
            throw new DomainException($"Cannot cancel analysis {Id}: it already finished ({Status}).");
        _state = _state with { Status = AnalysisStatus.Canceled, Failure = reason, CompletedAt = now };
        Raise(new AnalysisCanceled(Id, reason, now));
    }

    /// <summary>Finished analyses are kept for <paramref name="retention"/> so clients can fetch the result.</summary>
    public bool IsExpired(DateTimeOffset now, TimeSpan retention) =>
        _state.CompletedAt is { } completed && now - completed > retention;

    private void EnsureStatus(AnalysisStatus expected, string action)
    {
        if (_state.Status != expected)
            throw new DomainException($"Cannot {action} analysis {Id} while it is {_state.Status} (expected {expected}).");
    }
}

public sealed record AnalysisState(
    AnalysisStatus Status,
    AnalysisStage? Stage,
    int Progress,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Failure,
    MusicReport? Report);
