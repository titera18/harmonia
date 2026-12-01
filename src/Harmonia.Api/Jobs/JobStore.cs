using System.Collections.Concurrent;
using System.Threading.Channels;
using Harmonia.Api.Analysis;
using Microsoft.Extensions.Options;

namespace Harmonia.Api.Jobs;

/// <summary>In-memory job registry plus the bounded work queue that feeds the workers.</summary>
public sealed class JobStore
{
    private readonly ConcurrentDictionary<Guid, AnalysisJob> _jobs = new();
    private readonly Channel<AnalysisJob> _queue;

    public JobStore(IOptions<AnalysisOptions> options)
    {
        _queue = Channel.CreateBounded<AnalysisJob>(new BoundedChannelOptions(options.Value.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait, // TryWrite returns false when full → 503
        });
    }

    public ChannelReader<AnalysisJob> Queue => _queue.Reader;

    public int Count => _jobs.Count;

    /// <summary>Registers and enqueues a job. Returns false when the queue is full.</summary>
    public bool TryEnqueue(AnalysisJob job)
    {
        if (!_queue.Writer.TryWrite(job)) return false;
        _jobs[job.Id] = job;
        return true;
    }

    public AnalysisJob? Find(Guid id) => _jobs.GetValueOrDefault(id);

    public IEnumerable<AnalysisJob> All => _jobs.Values;

    public bool Remove(Guid id) => _jobs.TryRemove(id, out _);
}
