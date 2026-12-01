using Harmonia.Domain.Analyses;
using Harmonia.Domain.Common;
using Harmonia.Domain.Music;

namespace Harmonia.Application.Abstractions;

// Ports: what the use cases need from the outside world. Infrastructure provides
// the adapters (Python/CSnakes, channels, temp files, in-memory broadcast).

/// <summary>Turns a stored recording into a <see cref="MusicReport"/>.</summary>
public interface IMusicAnalyzer
{
    bool IsReady { get; }

    /// <summary>Prepares the runtime (e.g. loads Python and its packages).</summary>
    Task WarmUpAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs every <see cref="AnalysisStage"/> in order, awaiting <paramref name="onStage"/>
    /// before each one. Cancellation is honoured between stages.
    /// </summary>
    /// <exception cref="AudioAnalysisException">The audio could not be analysed (e.g. corrupt file).</exception>
    Task<MusicReport> AnalyzeAsync(
        AnalysisId id,
        string audioLocation,
        Func<AnalysisStage, Task> onStage,
        CancellationToken cancellationToken);
}

/// <summary>The recording itself was the problem (unreadable, too short…), not the system.</summary>
public sealed class AudioAnalysisException(string message, Exception? inner = null) : Exception(message, inner);

public interface IAudioStorage
{
    Task SaveAsync(AnalysisId id, AudioFormat format, Stream content, CancellationToken cancellationToken);

    /// <summary>Where the analyzer can read the recording from.</summary>
    string Locate(AnalysisId id, AudioFormat format);

    void Delete(AnalysisId id, AudioFormat format);
}

/// <summary>Bounded work queue between the API and the workers.</summary>
public interface IAnalysisBacklog
{
    /// <summary>Returns false when the queue is full (back-pressure instead of unbounded memory).</summary>
    bool TryEnqueue(AnalysisId id);

    IAsyncEnumerable<AnalysisId> DequeueAllAsync(CancellationToken cancellationToken);
}

/// <summary>Cancellation requests from clients, read by the worker that owns the analysis.</summary>
public interface IAnalysisCancellation
{
    CancellationToken TokenFor(AnalysisId id);

    void Request(AnalysisId id);

    void Forget(AnalysisId id);
}

public interface IDomainEventPublisher
{
    Task PublishAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken);
}

/// <summary>Live feed of analysis views, used for Server-Sent Events.</summary>
public interface IAnalysisUpdates
{
    IAnalysisSubscription Subscribe(AnalysisId id);
}

public interface IAnalysisSubscription : IDisposable
{
    IAsyncEnumerable<Contracts.AnalysisView> ReadAllAsync(CancellationToken cancellationToken);
}
