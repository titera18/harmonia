using System.ComponentModel.DataAnnotations;

namespace Harmonia.Api.Analysis;

public sealed class AnalysisOptions
{
    public const string SectionName = "Analysis";

    [Range(1, 200)]
    public int MaxUploadMegabytes { get; set; } = 30;

    /// <summary>Only the first N seconds of a file are analysed.</summary>
    [Range(10, 3600)]
    public double MaxAudioSeconds { get; set; } = 600;

    /// <summary>
    /// Concurrent jobs. Python holds the GIL for most of the pipeline, so values above
    /// 1–2 mostly add memory pressure rather than throughput.
    /// </summary>
    [Range(1, 16)]
    public int WorkerCount { get; set; } = 1;

    [Range(1, 1000)]
    public int QueueCapacity { get; set; } = 20;

    [Range(10, 3600)]
    public int JobTimeoutSeconds { get; set; } = 300;

    [Range(1, 1440)]
    public int JobRetentionMinutes { get; set; } = 60;

    [Range(16, 4096)]
    public int ChromagramMaxColumns { get; set; } = 512;

    public string[] AllowedExtensions { get; set; } = [".wav", ".mp3", ".flac", ".ogg"];

    /// <summary>Initialise Python when the app starts instead of on the first job.</summary>
    public bool WarmUpOnStartup { get; set; } = true;
}
