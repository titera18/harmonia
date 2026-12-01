using System.Text.Json.Serialization;
using System.Threading.Channels;
using Harmonia.Api.Analysis;

namespace Harmonia.Api.Jobs;

[JsonConverter(typeof(JsonStringEnumConverter<JobStatus>))]
public enum JobStatus { Queued, Running, Succeeded, Failed, Canceled }

/// <summary>Immutable view of a job, safe to serialise and push to SSE clients.</summary>
public sealed record JobSnapshot(
    Guid Id,
    string FileName,
    JobStatus Status,
    string? Stage,
    int Progress,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? Error,
    AnalysisResult? Result);

/// <summary>
/// Mutable job state. All mutations go through <see cref="_gate"/> and fan out a
/// snapshot to every SSE subscriber channel.
/// </summary>
public sealed class AnalysisJob(Guid id, string fileName, string audioPath, DateTimeOffset createdAt)
{
    private readonly Lock _gate = new();
    private readonly List<Channel<JobSnapshot>> _subscribers = [];
    private readonly CancellationTokenSource _cts = new();

    private JobStatus _status = JobStatus.Queued;
    private string? _stage;
    private int _progress;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _completedAt;
    private string? _error;
    private AnalysisResult? _result;

    public Guid Id { get; } = id;
    public string FileName { get; } = fileName;
    public string AudioPath { get; } = audioPath;
    public DateTimeOffset CreatedAt { get; } = createdAt;
    public CancellationToken CancellationToken => _cts.Token;

    public JobStatus Status { get { lock (_gate) return _status; } }

    public DateTimeOffset? CompletedAt { get { lock (_gate) return _completedAt; } }

    public bool IsTerminal => Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Canceled;

    public JobSnapshot Snapshot(bool includeResult = true)
    {
        lock (_gate) return SnapshotUnsafe(includeResult);
    }

    public void MarkRunning(DateTimeOffset now) =>
        Update(() => { _status = JobStatus.Running; _startedAt = now; _stage = "starting"; });

    public void ReportProgress(AnalysisProgress p) =>
        Update(() => { _stage = p.Stage; _progress = Math.Max(_progress, p.Percent); });

    public void MarkSucceeded(AnalysisResult result, DateTimeOffset now) =>
        Update(() => { _status = JobStatus.Succeeded; _result = result; _progress = 100; _stage = "done"; _completedAt = now; });

    public void MarkFailed(string error, DateTimeOffset now) =>
        Update(() => { _status = JobStatus.Failed; _error = error; _completedAt = now; });

    public void MarkCanceled(string reason, DateTimeOffset now) =>
        Update(() => { _status = JobStatus.Canceled; _error = reason; _completedAt = now; });

    /// <summary>Requests cancellation. Returns false if the job already finished.</summary>
    public bool RequestCancel()
    {
        if (IsTerminal) return false;
        _cts.Cancel();
        return true;
    }

    /// <summary>
    /// Subscribes to updates. The current state is delivered first; the channel
    /// completes when the job reaches a terminal state.
    /// </summary>
    public ChannelReader<JobSnapshot> Subscribe()
    {
        var channel = Channel.CreateBounded<JobSnapshot>(new BoundedChannelOptions(16)
        {
            FullMode = BoundedChannelFullMode.DropOldest, // slow clients just miss intermediate ticks
            SingleReader = true,
        });

        lock (_gate)
        {
            channel.Writer.TryWrite(SnapshotUnsafe(includeResult: true));
            if (_status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Canceled)
                channel.Writer.TryComplete();
            else
                _subscribers.Add(channel);
        }
        return channel.Reader;
    }

    public void Unsubscribe(ChannelReader<JobSnapshot> reader)
    {
        lock (_gate) _subscribers.RemoveAll(c => c.Reader == reader);
    }

    private void Update(Action mutate)
    {
        lock (_gate)
        {
            mutate();
            var terminal = _status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Canceled;
            var snapshot = SnapshotUnsafe(includeResult: terminal);
            foreach (var subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(snapshot);
                if (terminal) subscriber.Writer.TryComplete();
            }
            if (terminal) _subscribers.Clear();
        }
    }

    private JobSnapshot SnapshotUnsafe(bool includeResult) => new(
        Id, FileName, _status, _stage, _progress, CreatedAt, _startedAt, _completedAt, _error,
        includeResult ? _result : null);
}
