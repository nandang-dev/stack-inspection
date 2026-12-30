using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Contracts;
using StackInspection.Infrastructure.Fakes;
using StackInspection.Tests.Shared;

namespace StackInspection.Api.Tests;

/// <summary>Endpoint job + worker asli dengan fake vision dan antrean di memori.</summary>
public sealed class InspectionJobsApiTests : IClassFixture<StackInspectionsApiTests.FakeVisionFactory>
{
    private const string Jobs = "/api/v1/stack-inspections/jobs";
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly StackInspectionsApiTests.FakeVisionFactory _factory;
    private readonly InMemoryJobRepository _jobs = new();
    private readonly InMemoryPhotoStore _photos = new();

    public InspectionJobsApiTests(StackInspectionsApiTests.FakeVisionFactory factory)
    {
        _factory = factory;
    }

    private WebApplicationFactory<Program> Queue(params (string Key, string Value)[] settings) => _factory.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("Queue:Enabled", "true");
        builder.UseSetting("ConnectionStrings:StackInspection", "Host=tidak-dipakai");
        foreach ((string key, string value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IInspectionJobRepository>(_jobs);
            services.AddSingleton<IJobPhotoStore>(_photos);
        });
    });

    private static MultipartFormDataContent Upload(byte[] image)
    {
        ByteArrayContent file = new(image);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return new MultipartFormDataContent { { file, "image", "foto.jpg" }, { new StringContent("68410975,68582213,68140913"), "candidateSkus" } };
    }

    private static async Task<InspectionJobResponse> WaitAsync(HttpClient client, Uri location)
    {
        for (int i = 0; i < 100; i++)
        {
            InspectionJobResponse job = (await client.GetFromJsonAsync<InspectionJobResponse>(location, Json))!;
            if (job.Status is "succeeded" or "failed")
            {
                return job;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Job tidak selesai.");
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())?["code"]?.GetValue<string>();

    [Fact]
    public async Task Submit_FivePhotosAtOnce_AllAcceptedAndResultEqualsCollectSku()
    {
        using WebApplicationFactory<Program> factory = Queue();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.PostAsync(Jobs, Upload(Jpeg))));
        List<Guid> ids = [];
        foreach (HttpResponseMessage response in responses)
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            InspectionJobResponse accepted = (await response.Content.ReadFromJsonAsync<InspectionJobResponse>(Json))!;
            ids.Add(accepted.JobId);
            // Location relatif, sehingga benar juga di balik prefix reverse proxy
            Uri location = new(new Uri(new Uri("https://contoh.test/stack-inspection"), "/stack-inspection" + Jobs), response.Headers.Location!);
            Assert.Equal($"/stack-inspection{Jobs}/{accepted.JobId}", location.AbsolutePath);

            InspectionJobResponse job = await WaitAsync(client, new Uri($"{Jobs}/{accepted.JobId}", UriKind.Relative));
            Assert.Equal("succeeded", job.Status);
            Assert.Equal((48, 8, 6), (job.Result!.Cells.Count, job.Result.RowCount, job.Result.ColumnCount));
            response.Dispose();
        }

        Assert.Equal(0, _photos.Count);

        // struktur result = body collect-sku
        using HttpResponseMessage direct = await client.PostAsync("/api/v1/stack-inspections/collect-sku", Upload(Jpeg));
        JsonObject expected = JsonNode.Parse(await direct.Content.ReadAsStringAsync())!.AsObject();
        JsonObject actual = JsonNode.Parse(await client.GetStringAsync($"{Jobs}/{ids[0]}"))!["result"]!.AsObject();
        Assert.Equal(expected.Select(p => p.Key), actual.Select(p => p.Key));
        Assert.Equal(expected["cells"]!.ToJsonString(), actual["cells"]!.ToJsonString());
    }

    [Fact]
    public async Task CollectSku_WhileWorkerProcessesJob_Returns429()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using WebApplicationFactory<Program> queue = Queue();
        using WebApplicationFactory<Program> factory = queue.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<ICartonDetector>(sp =>
                new StackInspectionsApiTests.BlockingDetector(sp.GetRequiredService<FakeCartonDetector>(), started, release))));
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage submitted = await client.PostAsync(Jobs, Upload(Jpeg));
        InspectionJobResponse accepted = (await submitted.Content.ReadFromJsonAsync<InspectionJobResponse>(Json))!;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using HttpResponseMessage busy = await client.PostAsync("/api/v1/stack-inspections/collect-sku", Upload(Jpeg));
        using HttpResponseMessage queued = await client.PostAsync(Jobs, Upload(Jpeg)); // antrean tetap menerima
        release.SetResult();

        Assert.Equal((HttpStatusCode.TooManyRequests, "SERVER_BUSY"), (busy.StatusCode, await CodeAsync(busy)));
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        Assert.Equal("succeeded", (await WaitAsync(client, new Uri($"{Jobs}/{accepted.JobId}", UriKind.Relative))).Status);
    }

    [Fact]
    public async Task Submit_InvalidFormat_Returns400()
    {
        using WebApplicationFactory<Program> factory = Queue();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.PostAsync(Jobs, Upload([1, 2, 3, 4]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(JsonNode.Parse(await response.Content.ReadAsStringAsync())?["errors"]?["image"]);
    }

    [Fact]
    public async Task Submit_QueueFull_Returns503WithRetryAfter()
    {
        using WebApplicationFactory<Program> factory = Queue();
        using HttpClient client = factory.CreateClient();
        _photos.FreeDiskMb = 0;

        using HttpResponseMessage response = await client.PostAsync(Jobs, Upload(Jpeg));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("QUEUE_FULL", await CodeAsync(response));
        Assert.NotNull(response.Headers.RetryAfter);
    }

    [Fact]
    public async Task QueueDisabled_Returns503AndDirectEndpointStillWorks()
    {
        using HttpClient client = _factory.CreateClient(); // default appsettings: Queue:Enabled = false, tanpa connection string

        using HttpResponseMessage submit = await client.PostAsync(Jobs, Upload(Jpeg));
        using HttpResponseMessage get = await client.GetAsync($"{Jobs}/{Guid.NewGuid()}");
        using HttpResponseMessage direct = await client.PostAsync("/api/v1/stack-inspections/collect-sku", Upload(Jpeg));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "QUEUE_DISABLED"), (submit.StatusCode, await CodeAsync(submit)));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "QUEUE_DISABLED"), (get.StatusCode, await CodeAsync(get)));
        Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
    }

    [Fact]
    public async Task DatabaseDown_Returns503QueueUnavailable()
    {
        using WebApplicationFactory<Program> factory = Queue();
        using HttpClient client = factory.CreateClient();
        _jobs.FailWith = new NpgsqlException("mati");

        using HttpResponseMessage response = await client.PostAsync(Jobs, Upload(Jpeg));

        Assert.Equal((HttpStatusCode.ServiceUnavailable, "QUEUE_UNAVAILABLE"), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal(0, _photos.Count);
    }

    [Fact]
    public async Task Get_UnknownJob_Returns404AndListValidatesIds()
    {
        using WebApplicationFactory<Program> factory = Queue();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage unknown = await client.GetAsync($"{Jobs}/{Guid.NewGuid()}");
        using HttpResponseMessage list = await client.GetAsync($"{Jobs}?ids={Guid.NewGuid()}");
        using HttpResponseMessage invalid = await client.GetAsync($"{Jobs}?ids=abc");

        Assert.Equal((HttpStatusCode.NotFound, "JOB_NOT_FOUND"), (unknown.StatusCode, await CodeAsync(unknown)));
        Assert.Equal((HttpStatusCode.OK, "[]"), (list.StatusCode, await list.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Jobs_WithoutApiKey_Returns401()
    {
        using WebApplicationFactory<Program> factory = Queue();
        using HttpClient client = factory.Server.CreateClient();

        using HttpResponseMessage response = await client.PostAsync(Jobs, Upload(Jpeg));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void Enabled_WithoutConnectionString_FailsAtStartup()
    {
        using WebApplicationFactory<Program> factory = Queue(("ConnectionStrings:StackInspection", ""));

        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Swagger_DocumentsJobEndpoints()
    {
        using HttpClient client = _factory.CreateClient();

        JsonNode swagger = JsonNode.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"))!;

        Assert.NotNull(swagger["paths"]![Jobs]!["post"]!["responses"]!["202"]!["content"]!["application/json"]!["example"]);
        Assert.Equal(3, swagger["paths"]![$"{Jobs}/{{jobId}}"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["examples"]!.AsObject().Count);
        Assert.NotNull(swagger["paths"]![Jobs]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["example"]);
    }
}
