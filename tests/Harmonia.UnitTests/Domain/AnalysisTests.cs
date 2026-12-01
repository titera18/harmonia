using Harmonia.Domain.Analyses;
using Harmonia.Domain.Common;

namespace Harmonia.UnitTests.Domain;

public sealed class AnalysisTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Submit_creates_a_queued_analysis_and_raises_submitted()
    {
        var analysis = Analysis.Submit(TestData.Audio(), T0);

        Assert.Equal(AnalysisStatus.Queued, analysis.Status);
        Assert.Equal(0, analysis.State.Progress);
        Assert.IsType<AnalysisSubmitted>(Assert.Single(analysis.DequeueEvents()));
        Assert.Empty(analysis.PendingEvents);
    }

    [Fact]
    public void Happy_path_runs_every_stage_and_completes_at_100_percent()
    {
        var analysis = Analysis.Submit(TestData.Audio(), T0);
        analysis.Start(T0);
        foreach (var stage in AnalysisStageExtensions.Pipeline) analysis.Advance(stage, T0);
        analysis.Complete(TestData.Report(), T0.AddSeconds(30));

        var state = analysis.State;
        Assert.Equal(AnalysisStatus.Succeeded, state.Status);
        Assert.Equal(100, state.Progress);
        Assert.Equal(AnalysisStage.Chromagram, state.Stage);
        Assert.NotNull(state.Report);
        Assert.IsType<AnalysisSucceeded>(analysis.DequeueEvents()[^1]);
    }

    [Fact]
    public void Stages_cannot_go_backwards()
    {
        var analysis = Running();
        analysis.Advance(AnalysisStage.Key, T0);

        Assert.Throws<DomainException>(() => analysis.Advance(AnalysisStage.Tempo, T0));
    }

    [Fact]
    public void Cannot_advance_or_complete_before_starting()
    {
        var analysis = Analysis.Submit(TestData.Audio(), T0);

        Assert.Throws<DomainException>(() => analysis.Advance(AnalysisStage.Decoding, T0));
        Assert.Throws<DomainException>(() => analysis.Complete(TestData.Report(), T0));
        Assert.Throws<DomainException>(() => analysis.Fail("x", T0));
    }

    [Fact]
    public void Queued_analysis_can_be_canceled()
    {
        var analysis = Analysis.Submit(TestData.Audio(), T0);

        analysis.Cancel("Canceled before it started.", T0);

        Assert.Equal(AnalysisStatus.Canceled, analysis.Status);
        Assert.Equal("Canceled before it started.", analysis.State.Failure);
    }

    [Theory]
    [InlineData(AnalysisStatus.Succeeded)]
    [InlineData(AnalysisStatus.Failed)]
    [InlineData(AnalysisStatus.Canceled)]
    public void Finished_analysis_is_immutable(AnalysisStatus terminal)
    {
        var analysis = Running();
        switch (terminal)
        {
            case AnalysisStatus.Succeeded: analysis.Complete(TestData.Report(), T0); break;
            case AnalysisStatus.Failed: analysis.Fail("boom", T0); break;
            default: analysis.Cancel("stop", T0); break;
        }

        Assert.True(analysis.IsFinished);
        Assert.Throws<DomainException>(() => analysis.Cancel("again", T0));
        Assert.Throws<DomainException>(() => analysis.Start(T0));
        Assert.Throws<DomainException>(() => analysis.Complete(TestData.Report(), T0));
    }

    [Fact]
    public void Expires_only_after_finishing_and_retention()
    {
        var analysis = Running();
        Assert.False(analysis.IsExpired(T0.AddDays(1), TimeSpan.FromHours(1))); // still running

        analysis.Complete(TestData.Report(), T0);

        Assert.False(analysis.IsExpired(T0.AddMinutes(59), TimeSpan.FromHours(1)));
        Assert.True(analysis.IsExpired(T0.AddMinutes(61), TimeSpan.FromHours(1)));
    }

    private static Analysis Running()
    {
        var analysis = Analysis.Submit(TestData.Audio(), T0);
        analysis.Start(T0);
        return analysis;
    }
}
