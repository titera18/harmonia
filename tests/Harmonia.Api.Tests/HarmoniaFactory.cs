using Harmonia.Application.Abstractions;
using Harmonia.Domain.Analyses;
using Harmonia.Domain.Music;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Harmonia.Api.Tests;

/// <summary>Boots the real API (all layers) with only the Python analyzer swapped for a fake.</summary>
public sealed class HarmoniaFactory : WebApplicationFactory<Program>
{
    public FakeAnalyzer Analyzer { get; } = new();

    public Dictionary<string, string?> Settings { get; } = new()
    {
        ["Analysis:WarmUpOnStartup"] = "false",
        ["RateLimit:UploadsPerMinute"] = "1000",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        foreach (var (key, value) in Settings) builder.UseSetting(key, value);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IMusicAnalyzer>();
            services.AddSingleton<IMusicAnalyzer>(Analyzer);
        });
    }
}

public sealed class FakeAnalyzer : IMusicAnalyzer
{
    /// <summary>When set, the run waits on it after the first stage (to test cancel/queue).</summary>
    public TaskCompletionSource? Gate { get; set; }

    public Exception? Failure { get; set; }

    public bool IsReady => true;

    public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<MusicReport> AnalyzeAsync(
        AnalysisId id, string audioLocation, Func<AnalysisStage, Task> onStage, CancellationToken cancellationToken)
    {
        await onStage(AnalysisStage.Decoding);
        if (Gate is { } gate) await gate.Task.WaitAsync(cancellationToken);
        if (Failure is { } failure) throw failure;
        foreach (var stage in AnalysisStageExtensions.Pipeline.Skip(1))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await onStage(stage);
            await Task.Delay(5, cancellationToken);
        }
        return Sample;
    }

    public static readonly MusicReport Sample = new(
        new AudioSummary(16, 22050, -18.5, 12.3, 1800, 0.05),
        new Tempo(120, 120, null, [new TempoCandidate(60, 0.3), new TempoCandidate(120, 0.7)], 0.9, [0.5, 1.0]),
        new MusicalKey(PitchClass.A, Mode.Minor, 0.88, 0.6, ModeSource.Profile,
            [new KeyCandidate(PitchClass.C, Mode.Major, 0.71)],
            new Dictionary<PitchClass, double> { [PitchClass.A] = 1.0 }),
        new ChordProgression(ChordResolution.Beat,
        [
            new ChordSegment(Chord.Minor(PitchClass.A), new TimeRange(0, 2), 0.8),
            new ChordSegment(Chord.Minor(PitchClass.D), new TimeRange(2, 3), 0.8),
            new ChordSegment(Chord.Major(PitchClass.E), new TimeRange(3, 3.5), 0.8),
        ]),
        new SongStructure([new Section("A", new TimeRange(0, 8), 0.7, false, false), new Section("B", new TimeRange(8, 16), 1, false, false)]),
        new Chromagram(Enumerable.Range(0, 12).Select(_ => new[] { 0.1f, 0.2f }).ToArray()));
}
