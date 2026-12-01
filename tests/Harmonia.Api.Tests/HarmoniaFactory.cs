using Harmonia.Api.Analysis;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Harmonia.Api.Tests;

/// <summary>Boots the real API with Python swapped for <see cref="FakeAnalyzer"/>.</summary>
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
    /// <summary>When set, the analysis waits on it after the first stage (to test cancel/queue).</summary>
    public TaskCompletionSource? Gate { get; set; }

    public Exception? Failure { get; set; }

    public bool IsReady => true;

    public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<AnalysisResult> AnalyzeAsync(
        string jobId, string audioPath, IProgress<AnalysisProgress> progress, CancellationToken cancellationToken)
    {
        progress.Report(new AnalysisProgress("decoding", 5));
        if (Gate is { } gate) await gate.Task.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (Failure is { } failure) throw failure;
        progress.Report(new AnalysisProgress("tempo", 35));
        await Task.Delay(20, cancellationToken);
        return Sample;
    }

    public static readonly AnalysisResult Sample = new(
        new SummaryResult(16, 22050, -18.5, 12.3, 1800, 0.05),
        new TempoResult(120, 120, null, [new TempoCandidate(60, 0.3), new TempoCandidate(120, 0.7)], 0.9, 32, [0.5, 1.0]),
        new KeyResult("A", "minor", "A minor", 0.88, 0.6, "profile",
            [new KeyAlternative("C major", 0.71)],
            new Dictionary<string, double> { ["A"] = 1.0 }),
        new ChordsResult("beat", ["Am", "Dm", "E"], [new ChordSegment("Am", 0, 2, 0.8)]),
        new StructureResult("AB", [new Section("A", 0, 8, 0.7, false, false), new Section("B", 8, 16, 1, false, false)]),
        new Chromagram(["C"], [[0.1f, 0.2f]]));
}
