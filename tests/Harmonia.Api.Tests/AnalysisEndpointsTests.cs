using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Harmonia.Application.Abstractions;
using Harmonia.Application.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace Harmonia.Api.Tests;

/// <summary>End-to-end through HTTP → use cases → domain → in-memory adapters (Python faked).</summary>
public sealed class AnalysisEndpointsTests : IDisposable
{
    private readonly HarmoniaFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Upload_then_poll_returns_full_analysis()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsync("/api/analyses", AudioForm("song.wav"));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        var view = await WaitForFinishedAsync(client, response.Headers.Location!);
        Assert.Equal("Succeeded", view.Status);
        Assert.Equal(100, view.Progress);
        Assert.Equal("song.wav", view.FileName);
        Assert.Equal(120, view.Result!.Tempo.Bpm);
        Assert.Equal("A minor", view.Result.Key.Label);
        Assert.Equal("profile", view.Result.Key.ModeSource);
        Assert.Equal(["Am", "Dm", "E"], view.Result.Chords.Vocabulary); // computed by the domain
        Assert.Equal("AB", view.Result.Structure.Form);
    }

    [Theory]
    [InlineData("notes.txt", HttpStatusCode.UnsupportedMediaType, "audio.unsupported_format")]
    [InlineData("virus.exe", HttpStatusCode.UnsupportedMediaType, "audio.unsupported_format")]
    public async Task Rejects_unsupported_extensions(string fileName, HttpStatusCode expected, string code)
    {
        var response = await _factory.CreateClient().PostAsync("/api/analyses", AudioForm(fileName));

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(code, problem!.Title);
    }

    [Fact]
    public async Task Rejects_empty_file()
    {
        var response = await _factory.CreateClient().PostAsync("/api/analyses", AudioForm("song.mp3", bytes: 0));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_analysis_is_404()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/analyses/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/analyses/{Guid.NewGuid()}/events")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/analyses/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Events_stream_progress_then_completed()
    {
        _factory.Analyzer.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = _factory.CreateClient();
        var created = await CreateAsync(client);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/analyses/{created.Id}/events");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        _factory.Analyzer.Gate.SetResult();
        var body = await response.Content.ReadAsStringAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("event: progress", body);
        Assert.Contains("\"stage\":\"chords\"", body);
        Assert.Contains("event: completed", body);
        Assert.Contains("\"status\":\"Succeeded\"", body);
        Assert.Contains("\"bpm\":120", body);
    }

    [Fact]
    public async Task Delete_cancels_a_running_analysis()
    {
        _factory.Analyzer.Gate = new TaskCompletionSource(); // never released
        var client = _factory.CreateClient();
        var created = await CreateAsync(client);
        await WaitForStatusAsync(client, created.Id, "Running");

        var cancel = await client.DeleteAsync($"/api/analyses/{created.Id}");
        Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);

        var view = await WaitForFinishedAsync(client, new Uri($"/api/analyses/{created.Id}", UriKind.Relative));
        Assert.Equal("Canceled", view.Status);
        Assert.Equal("Canceled by client.", view.Error);

        // A finished analysis cannot be canceled again.
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/analyses/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Unreadable_audio_fails_with_the_reason()
    {
        _factory.Analyzer.Failure = new AudioAnalysisException("audio is empty or shorter than 1 second");
        var client = _factory.CreateClient();
        var created = await CreateAsync(client);

        var view = await WaitForFinishedAsync(client, new Uri($"/api/analyses/{created.Id}", UriKind.Relative));

        Assert.Equal("Failed", view.Status);
        Assert.Equal("Could not analyse audio: audio is empty or shorter than 1 second", view.Error);
    }

    [Fact]
    public async Task Unexpected_errors_fail_without_leaking_details()
    {
        _factory.Analyzer.Failure = new InvalidOperationException("boom");
        var client = _factory.CreateClient();
        var created = await CreateAsync(client);

        var view = await WaitForFinishedAsync(client, new Uri($"/api/analyses/{created.Id}", UriKind.Relative));

        Assert.Equal("Failed", view.Status);
        Assert.DoesNotContain("boom", view.Error);
    }

    [Fact]
    public async Task Full_queue_returns_503()
    {
        _factory.Settings["Analysis:QueueCapacity"] = "1";
        _factory.Analyzer.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = _factory.CreateClient();

        var first = await CreateAsync(client);
        await WaitForStatusAsync(client, first.Id, "Running"); // worker holds analysis 1
        await CreateAsync(client);                             // analysis 2 fills the queue

        var third = await client.PostAsync("/api/analyses", AudioForm("c.wav"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, third.StatusCode);
        _factory.Analyzer.Gate.SetResult();
    }

    [Fact]
    public async Task OpenApi_document_is_published()
    {
        var doc = await _factory.CreateClient().GetStringAsync("/openapi/v1.json");
        Assert.Contains("/api/analyses", doc);
    }

    [Fact]
    public async Task Swagger_ui_is_served_and_root_redirects_to_it()
    {
        var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        var root = await client.GetAsync("/");
        Assert.Equal("/swagger", root.Headers.Location?.OriginalString);

        var ui = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
        Assert.Contains("swagger-ui", await ui.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Ready_health_check_passes_when_analyzer_is_ready()
    {
        var response = await _factory.CreateClient().GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static MultipartFormDataContent AudioForm(string fileName, int bytes = 1024)
    {
        var file = new ByteArrayContent(new byte[bytes]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent { { file, "file", fileName } };
    }

    private static async Task<AnalysisView> CreateAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/analyses", AudioForm("a.wav"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AnalysisView>())!;
    }

    private static Task<AnalysisView> WaitForFinishedAsync(HttpClient client, Uri location) =>
        PollAsync(client, location, v => v.IsFinished);

    private static Task<AnalysisView> WaitForStatusAsync(HttpClient client, Guid id, string status) =>
        PollAsync(client, new Uri($"/api/analyses/{id}", UriKind.Relative), v => v.Status == status);

    private static async Task<AnalysisView> PollAsync(HttpClient client, Uri location, Func<AnalysisView, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var view = (await client.GetFromJsonAsync<AnalysisView>(location))!;
            if (done(view)) return view;
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Analysis stuck in {view.Status}");
            await Task.Delay(25);
        }
    }
}
