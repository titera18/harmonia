using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Harmonia.Application.Contracts;
using Harmonia.Application.UseCases;
using Harmonia.Domain.Analyses;

namespace Harmonia.Api.Endpoints;

/// <summary>HTTP adapter: translates requests into use-case calls and results into HTTP responses.</summary>
public static class AnalysisEndpoints
{
    public const string UploadRateLimitPolicy = "uploads";

    public static IEndpointRouteBuilder MapAnalysisEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/analyses").WithTags("Analyses");

        group.MapPost("/", SubmitAsync)
            .DisableAntiforgery()
            .RequireRateLimiting(UploadRateLimitPolicy)
            .WithName("CreateAnalysis")
            .WithSummary("Upload an audio file and queue it for analysis")
            .WithDescription("Accepts WAV, MP3, FLAC or OGG as multipart/form-data (field `file`). " +
                             "Returns 202 with the job; follow `Location` or subscribe to `/events`.")
            .Produces<AnalysisView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetAnalysis")
            .WithSummary("Get status and, when finished, the full analysis")
            .Produces<AnalysisView>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/events", WatchAsync)
            .WithName("StreamAnalysisEvents")
            .WithSummary("Server-Sent Events stream of progress until the analysis finishes")
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", CancelAsync)
            .WithName("CancelAnalysis")
            .WithSummary("Cancel a queued or running analysis (takes effect at the next stage boundary)")
            .Produces<AnalysisView>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }

    private static async Task<IResult> SubmitAsync(IFormFile file, SubmitAnalysis useCase, CancellationToken cancellationToken)
    {
        await using var content = file.OpenReadStream();
        var result = await useCase.HandleAsync(new SubmitAnalysisCommand(file.FileName, file.Length, content), cancellationToken);
        return result.ToHttpResult(view => TypedResults.AcceptedAtRoute(view, "GetAnalysis", new { id = view.Id }));
    }

    private static async Task<IResult> GetAsync(Guid id, GetAnalysis useCase, CancellationToken cancellationToken) =>
        (await useCase.HandleAsync(new AnalysisId(id), cancellationToken)).ToHttpResult(TypedResults.Ok);

    private static async Task<IResult> CancelAsync(Guid id, CancelAnalysis useCase, CancellationToken cancellationToken) =>
        (await useCase.HandleAsync(new AnalysisId(id), cancellationToken))
            .ToHttpResult(view => TypedResults.Accepted((string?)null, view));

    private static async Task<IResult> WatchAsync(Guid id, WatchAnalysis useCase, CancellationToken cancellationToken) =>
        (await useCase.HandleAsync(new AnalysisId(id), cancellationToken))
            .ToHttpResult(views => TypedResults.ServerSentEvents(ToSse(views, cancellationToken)));

    private static async IAsyncEnumerable<SseItem<AnalysisView>> ToSse(
        IAsyncEnumerable<AnalysisView> views, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var view in views.WithCancellation(cancellationToken))
        {
            var eventType = view.Status switch
            {
                nameof(AnalysisStatus.Succeeded) => "completed",
                nameof(AnalysisStatus.Failed) => "failed",
                nameof(AnalysisStatus.Canceled) => "canceled",
                _ => "progress",
            };
            yield return new SseItem<AnalysisView>(view, eventType);
        }
    }
}
