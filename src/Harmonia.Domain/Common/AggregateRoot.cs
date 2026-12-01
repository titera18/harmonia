namespace Harmonia.Domain.Common;

public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}

/// <summary>Consistency boundary that records what happened to it as domain events.</summary>
public abstract class AggregateRoot<TId>
    where TId : notnull
{
    private readonly List<IDomainEvent> _events = [];

    protected AggregateRoot(TId id) => Id = id;

    public TId Id { get; }

    public IReadOnlyList<IDomainEvent> PendingEvents => _events;

    /// <summary>Returns and clears the events raised since the last call.</summary>
    public IReadOnlyList<IDomainEvent> DequeueEvents()
    {
        var events = _events.ToArray();
        _events.Clear();
        return events;
    }

    protected void Raise(IDomainEvent domainEvent) => _events.Add(domainEvent);
}
