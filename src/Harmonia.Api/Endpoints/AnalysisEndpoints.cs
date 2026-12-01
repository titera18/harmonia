using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Harmonia.Api.Analysis;
using Harmonia.Api.Jobs;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Harmonia.Api.Endpoints;

public static class AnalysisEndpoints
{
    public const string UploadRateLimitPolicy = "uploads";

    public static IEndpointRouteBuilder MapAnalysisEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/analyses").WithTags("Analyses");

        group.MapPost("/", CreateAsync)
            .DisableAntiforgery()
            .RequireRateLimiting(UploadRateLimitPolicy)
            .WithName("CreateAnalysis")
            .WithSummary("Upload an audio file and queue it for analysis")
            .WithDescription("Accepts WAV, MP3, FLAC or OGG as multipart/form-data (field `file`). " +
                             "Returns 202 with the job; follow `Location` or subscribe to `/events`.");

        group.MapGet("/{id:guid}", Get)
            .WithName("GetAnalysis")
            .WithSummary("Get job status and, when finished, the full analysis");

        group.MapGet("/{id:guid}/events", Events)
            .WithName("StreamAnalysisEvents")
            .WithSummary("Server-Sent Events stream of progress until the job finishes");

        group.MapDelete("/{id:guid}", Cancel)
            .WithName("CancelAnalysis")
            .WithSummary("Cancel a queued or running job (takes effect at the next stage boundary)");

        return app;
    }

    internal static async Task<Results<AcceptedAtRoute<JobSnapshot>, ProblemHttpResult>> CreateAsync(
        IFormFile file,
        JobStore store,
        IOptions<AnalysisOptions> options,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var opts = options.Value;
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();

        if (file.Length == 0)
            return Problem(StatusCodes.Status400BadRequest, "Empty file", "The uploaded file has no content.");

        if (!opts.AllowedExtensions.Contains(extension))
            return Problem(StatusCodes.Status415UnsupportedMediaType, "Unsupported format",
                $"Allowed extensions: {string.Join(", ", opts.AllowedExtensions)}.");

        if (file.Length > opts.MaxUploadMegabytes * 1024L * 1024L)
            return Problem(StatusCodes.Status413PayloadTooLarge, "File too large",
                $"Maximum size is {opts.MaxUploadMegabytes} MB.");

        var id = Guid.CreateVersion7();
        var directory = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), "harmonia"));
        // Never trust the client file name for the path; keep it only as metadata.
        var path = Path.Join(directory.FullName, $"{id:N}{extension}");
        await using (var target = File.Create(path))
        {
            await file.CopyToAsync(target, cancellationToken);
        }

        var job = new AnalysisJob(id, Path.GetFileName(file.FileName), path, time.GetUtcNow());
        if (!store.TryEnqueue(job))
        {
            File.Delete(path);
            return Problem(StatusCodes.Status503ServiceUnavailable, "Queue is full",
                "Too many analyses in progress. Retry in a minute.");
        }

        return TypedResults.AcceptedAtRoute(job.Snapshot(), "GetAnalysis", new { id });
    }

    internal static Results<Ok<JobSnapshot>, NotFound> Get(Guid id, JobStore store) =>
        store.Find(id) is { } job ? TypedResults.Ok(job.Snapshot()) : TypedResults.NotFound();

    internal static Results<ServerSentEventsResult<JobSnapshot>, NotFound> Events(
        Guid id, JobStore store, CancellationToken cancellationToken)
    {
        if (store.Find(id) is not { } job) return TypedResults.NotFound();
        return TypedResults.ServerSentEvents(Stream(job, cancellationToken));

        static async IAsyncEnumerable<SseItem<JobSnapshot>> Stream(
            AnalysisJob job, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var reader = job.Subscribe();
            try
            {
                await foreach (var snapshot in reader.ReadAllAsync(cancellationToken))
                {
                    var eventType = snapshot.Status switch
                    {
                        JobStatus.Succeeded => "completed",
                        JobStatus.Failed => "failed",
                        JobStatus.Canceled => "canceled",
                        _ => "progress",
                    };
                    yield return new SseItem<JobSnapshot>(snapshot, eventType);
                }
            }
            finally
            {
                job.Unsubscribe(reader);
            }
        }
    }

    internal static Results<Accepted<JobSnapshot>, NotFound, Conflict<JobSnapshot>> Cancel(Guid id, JobStore store)
    {
        if (store.Find(id) is not { } job) return TypedResults.NotFound();
        return job.RequestCancel()
            ? TypedResults.Accepted((string?)null, job.Snapshot())
            : TypedResults.Conflict(job.Snapshot());
    }

    private static ProblemHttpResult Problem(int status, string title, string detail) =>
        TypedResults.Problem(statusCode: status, title: title, detail: detail);
}
