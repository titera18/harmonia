using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Harmonia.Api.Jobs;

namespace Harmonia.Api.Tests;

public sealed class AnalysisEndpointsTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HarmoniaFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Upload_then_poll_returns_full_analysis()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsync("/api/analyses", AudioForm("song.wav"));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        var job = await WaitForTerminalAsync(client, response.Headers.Location!);
        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.Equal(100, job.Progress);
        Assert.Equal("song.wav", job.FileName);
        Assert.Equal(120, job.Result!.Tempo.Bpm);
        Assert.Equal("A minor", job.Result.Key.Label);
    }

    [Theory]
    [InlineData("notes.txt", HttpStatusCode.UnsupportedMediaType)]
    [InlineData("virus.exe", HttpStatusCode.UnsupportedMediaType)]
    public async Task Rejects_unsupported_extensions(string fileName, HttpStatusCode expected)
    {
        var response = await _factory.CreateClient().PostAsync("/api/analyses", AudioForm(fileName));
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Rejects_empty_file()
    {
        var response = await _factory.CreateClient().PostAsync("/api/analyses", AudioForm("song.mp3", bytes: 0));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_job_is_404()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/analyses/{Guid.NewGuid()}")).StatusCode);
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
        Assert.Contains("event: completed", body);
        Assert.Contains("\"bpm\":120", body);
    }

    [Fact]
    public async Task Delete_cancels_a_running_job()
    {
        _factory.Analyzer.Gate = new TaskCompletionSource(); // never released
        var client = _factory.CreateClient();
        var created = await CreateAsync(client);
        await WaitForStatusAsync(client, created.Id, JobStatus.Running);

        var cancel = await client.DeleteAsync($"/api/analyses/{created.Id}");
        Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);

        var job = await WaitForTerminalAsync(client, new Uri($"/api/analyses/{created.Id}", UriKind.Relative));
        Assert.Equal(JobStatus.Canceled, job.Status);

        // A finished job cannot be canceled again.
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/analyses/{created.Id}")).StatusCode);
    }

    [Fact]
    public async Task Python_errors_mark_the_job_failed()
    {
        _factory.Analyzer.Failure = new InvalidOperationException("boom");
        var client = _factory.CreateClient();
        var created = await CreateAsync(client);

        var job = await WaitForTerminalAsync(client, new Uri($"/api/analyses/{created.Id}", UriKind.Relative));

        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.DoesNotContain("boom", job.Error); // internal details are not leaked
    }

    [Fact]
    public async Task Full_queue_returns_503()
    {
        _factory.Settings["Analysis:QueueCapacity"] = "1";
        _factory.Analyzer.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = _factory.CreateClient();

        var first = await CreateAsync(client);
        await WaitForStatusAsync(client, first.Id, JobStatus.Running); // worker holds job 1
        await CreateAsync(client);                                     // job 2 fills the queue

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

    private static async Task<JobSnapshot> CreateAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/analyses", AudioForm("a.wav"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JobSnapshot>(Json))!;
    }

    private static Task<JobSnapshot> WaitForTerminalAsync(HttpClient client, Uri location) =>
        PollAsync(client, location, j => j.Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Canceled);

    private static Task<JobSnapshot> WaitForStatusAsync(HttpClient client, Guid id, JobStatus status) =>
        PollAsync(client, new Uri($"/api/analyses/{id}", UriKind.Relative), j => j.Status == status);

    private static async Task<JobSnapshot> PollAsync(HttpClient client, Uri location, Func<JobSnapshot, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var job = (await client.GetFromJsonAsync<JobSnapshot>(location, Json))!;
            if (done(job)) return job;
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Job stuck in {job.Status}");
            await Task.Delay(25);
        }
    }
}
