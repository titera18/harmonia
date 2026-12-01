using Harmonia.Api.Analysis;
using Harmonia.Api.Jobs;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Harmonia.Api.Tests;

public sealed class JobCleanupServiceTests
{
    [Fact]
    public void Sweep_removes_only_finished_jobs_older_than_retention()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
        var options = Options.Create(new AnalysisOptions { JobRetentionMinutes = 60, QueueCapacity = 10 });
        var store = new JobStore(options);
        var sweeper = new JobCleanupService(store, options, time);

        var old = NewJob(time);
        var running = NewJob(time);
        var recent = NewJob(time);
        store.TryEnqueue(old);
        store.TryEnqueue(running);
        store.TryEnqueue(recent);

        old.MarkSucceeded(FakeAnalyzer.Sample, time.GetUtcNow());
        running.MarkRunning(time.GetUtcNow());
        time.Advance(TimeSpan.FromMinutes(50));
        recent.MarkFailed("x", time.GetUtcNow());
        time.Advance(TimeSpan.FromMinutes(20));

        Assert.Equal(1, sweeper.Sweep());
        Assert.Null(store.Find(old.Id));
        Assert.NotNull(store.Find(running.Id));
        Assert.NotNull(store.Find(recent.Id));
    }

    [Fact]
    public async Task Late_subscriber_to_a_finished_job_gets_final_state_and_completes()
    {
        var job = NewJob(TimeProvider.System);
        job.MarkSucceeded(FakeAnalyzer.Sample, DateTimeOffset.UtcNow);

        var updates = new List<JobSnapshot>();
        await foreach (var s in job.Subscribe().ReadAllAsync()) updates.Add(s);

        var only = Assert.Single(updates);
        Assert.Equal(JobStatus.Succeeded, only.Status);
        Assert.NotNull(only.Result);
    }

    private static AnalysisJob NewJob(TimeProvider time) =>
        new(Guid.NewGuid(), "a.wav", "missing.wav", time.GetUtcNow());
}
