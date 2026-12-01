using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Harmonia.Application;
using Harmonia.Application.Abstractions;
using Harmonia.Application.Contracts;
using Harmonia.Domain.Analyses;
using Harmonia.Domain.Common;
using Microsoft.Extensions.Options;

namespace Harmonia.Infrastructure.Messaging;

/// <summary>Bounded channel: when full, submissions are rejected (503) instead of piling up.</summary>
internal sealed class ChannelAnalysisBacklog(IOptions<AnalysisOptions> options) : IAnalysisBacklog
{
    private readonly Channel<AnalysisId> _channel = Channel.CreateBounded<AnalysisId>(
        new BoundedChannelOptions(options.Value.QueueCapacity) { FullMode = BoundedChannelFullMode.Wait });

    public bool TryEnqueue(AnalysisId id) => _channel.Writer.TryWrite(id);

    public IAsyncEnumerable<AnalysisId> DequeueAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);
}

internal sealed class AnalysisCancellationRegistry : IAnalysisCancellation, IDisposable
{
    private readonly ConcurrentDictionary<AnalysisId, CancellationTokenSource> _sources = new();

    public CancellationToken TokenFor(AnalysisId id) => Source(id).Token;

    public void Request(AnalysisId id) => Source(id).Cancel();

    public void Forget(AnalysisId id)
    {
        if (_sources.TryRemove(id, out var source)) source.Dispose();
    }

    public void Dispose()
    {
        foreach (var source in _sources.Values) source.Dispose();
        _sources.Clear();
    }

    private CancellationTokenSource Source(AnalysisId id) => _sources.GetOrAdd(id, _ => new CancellationTokenSource());
}

/// <summary>
/// Turns domain events into live <see cref="AnalysisView"/> updates for SSE subscribers.
/// Each subscriber has a small bounded channel: a slow client drops intermediate
/// progress ticks (<c>DropOldest</c>) and can never block the worker.
/// </summary>
internal sealed class AnalysisUpdatesBroadcaster(IAnalysisRepository repository) : IDomainEventPublisher, IAnalysisUpdates
{
    private readonly ConcurrentDictionary<AnalysisId, ConcurrentDictionary<Subscription, byte>> _subscribers = new();

    public async Task PublishAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken)
    {
        var changed = events.OfType<AnalysisEvent>().Select(e => e.AnalysisId).Distinct();
        foreach (var id in changed)
        {
            if (!_subscribers.TryGetValue(id, out var subscribers) || subscribers.IsEmpty) continue;
            if (await repository.GetAsync(id, cancellationToken) is not { } analysis) continue;

            var view = AnalysisView.From(analysis);
            foreach (var subscriber in subscribers.Keys) subscriber.Push(view);
        }
    }

    public IAnalysisSubscription Subscribe(AnalysisId id)
    {
        var subscription = new Subscription(this, id);
        _subscribers.GetOrAdd(id, _ => new()).TryAdd(subscription, 0);
        return subscription;
    }

    private void Remove(Subscription subscription)
    {
        if (_subscribers.TryGetValue(subscription.Id, out var subscribers))
        {
            subscribers.TryRemove(subscription, out _);
            if (subscribers.IsEmpty) _subscribers.TryRemove(new(subscription.Id, subscribers));
        }
    }

    private sealed class Subscription(AnalysisUpdatesBroadcaster owner, AnalysisId id) : IAnalysisSubscription
    {
        private readonly Channel<AnalysisView> _channel = Channel.CreateBounded<AnalysisView>(
            new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        public AnalysisId Id { get; } = id;

        public void Push(AnalysisView view)
        {
            _channel.Writer.TryWrite(view);
            if (view.IsFinished) _channel.Writer.TryComplete();
        }

        public async IAsyncEnumerable<AnalysisView> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var view in _channel.Reader.ReadAllAsync(cancellationToken))
                yield return view;
        }

        public void Dispose()
        {
            _channel.Writer.TryComplete();
            owner.Remove(this);
        }
    }
}
