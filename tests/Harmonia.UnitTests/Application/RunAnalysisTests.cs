using Harmonia.Application;
using Harmonia.Application.Abstractions;
using Harmonia.Application.UseCases;
using Harmonia.Domain.Analyses;
using Harmonia.Domain.Common;
using Harmonia.Domain.Music;
using Harmonia.Infrastructure.Messaging;
using Harmonia.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Harmonia.UnitTests.Application;

public sealed class RunAnalysisTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly InMemoryAnalysisRepository _repository = new();
    private readonly AnalysisCancellationRegistry _cancellation = new();
    private readonly RecordingStorage _storage = new();
    private readonly RecordingPublisher _events = new();
    private readonly StubAnalyzer _analyzer = new();

    public void Dispose() => _cancellation.Dispose();

    [Fact]
    public async Task Successful_run_completes_publishes_every_change_and_deletes_the_audio()
    {
        var analysis = await QueuedAsync();

        await Sut().HandleAsync(analysis.Id, CancellationToken.None);

        Assert.Equal(AnalysisStatus.Succeeded, analysis.Status);
        Assert.Contains(analysis.Id, _storage.Deleted);
        Assert.IsType<AnalysisStarted>(_events.Published[0]);
        Assert.Equal(AnalysisStageExtensions.Pipeline.Count, _events.Published.OfType<AnalysisProgressed>().Count());
        Assert.IsType<AnalysisSucceeded>(_events.Published[^1]);
    }

    [Fact]
    public async Task Cancellation_requested_while_queued_cancels_without_running()
    {
        var analysis = await QueuedAsync();
        _cancellation.Request(analysis.Id);

        await Sut().HandleAsync(analysis.Id, CancellationToken.None);

        Assert.Equal(AnalysisStatus.Canceled, analysis.Status);
        Assert.Equal(0, _analyzer.Calls);
    }

    [Fact]
    public async Task Cancellation_during_a_run_is_recorded_by_the_worker()
    {
        var analysis = await QueuedAsync();
        _analyzer.OnStage = stage =>
        {
            if (stage == AnalysisStage.Key) _cancellation.Request(analysis.Id);
        };

        await Sut().HandleAsync(analysis.Id, CancellationToken.None);

        Assert.Equal(AnalysisStatus.Canceled, analysis.Status);
        Assert.Equal("Canceled by client.", analysis.State.Failure);
    }

    [Fact]
    public async Task Unreadable_audio_fails_with_the_reason()
    {
        var analysis = await QueuedAsync();
        _analyzer.Failure = new AudioAnalysisException("audio is empty or shorter than 1 second");

        await Sut().HandleAsync(analysis.Id, CancellationToken.None);

        Assert.Equal(AnalysisStatus.Failed, analysis.Status);
        Assert.Contains("shorter than 1 second", analysis.State.Failure);
    }

    [Fact]
    public async Task Unexpected_errors_fail_without_leaking_details()
    {
        var analysis = await QueuedAsync();
        _analyzer.Failure = new InvalidOperationException("secret stack detail");

        await Sut().HandleAsync(analysis.Id, CancellationToken.None);

        Assert.Equal(AnalysisStatus.Failed, analysis.Status);
        Assert.DoesNotContain("secret", analysis.State.Failure);
        Assert.Contains(analysis.Id, _storage.Deleted);
    }

    [Fact]
    public async Task Purge_removes_only_expired_analyses()
    {
        var options = Options.Create(new AnalysisOptions { RetentionMinutes = 60 });
        var old = await QueuedAsync();
        await Sut().HandleAsync(old.Id, CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(61));
        var fresh = await QueuedAsync();

        var removed = await new PurgeExpiredAnalyses(_repository, options, _time).HandleAsync(CancellationToken.None);

        Assert.Equal(1, removed);
        Assert.Null(await _repository.GetAsync(old.Id, CancellationToken.None));
        Assert.NotNull(await _repository.GetAsync(fresh.Id, CancellationToken.None));
    }

    private RunAnalysis Sut() => new(
        _repository, _analyzer, _storage, _cancellation, _events,
        Options.Create(new AnalysisOptions()), _time, NullLogger<RunAnalysis>.Instance);

    private async Task<Analysis> QueuedAsync()
    {
        var analysis = Analysis.Submit(TestData.Audio(), _time.GetUtcNow());
        analysis.DequeueEvents();
        await _repository.AddAsync(analysis, CancellationToken.None);
        return analysis;
    }

    private sealed class StubAnalyzer : IMusicAnalyzer
    {
        public Exception? Failure { get; set; }

        public Action<AnalysisStage>? OnStage { get; set; }

        public int Calls { get; private set; }

        public bool IsReady => true;

        public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<MusicReport> AnalyzeAsync(AnalysisId id, string audioLocation, Func<AnalysisStage, Task> onStage, CancellationToken cancellationToken)
        {
            Calls++;
            foreach (var stage in AnalysisStageExtensions.Pipeline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await onStage(stage);
                OnStage?.Invoke(stage);
                if (Failure is not null) throw Failure;
            }
            return TestData.Report();
        }
    }

    private sealed class RecordingStorage : IAudioStorage
    {
        public List<AnalysisId> Deleted { get; } = [];

        public Task SaveAsync(AnalysisId id, AudioFormat format, Stream content, CancellationToken cancellationToken) => Task.CompletedTask;

        public string Locate(AnalysisId id, AudioFormat format) => $"/tmp/{id}{format.Extension()}";

        public void Delete(AnalysisId id, AudioFormat format) => Deleted.Add(id);
    }

    private sealed class RecordingPublisher : IDomainEventPublisher
    {
        public List<IDomainEvent> Published { get; } = [];

        public Task PublishAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken)
        {
            Published.AddRange(events);
            return Task.CompletedTask;
        }
    }
}
