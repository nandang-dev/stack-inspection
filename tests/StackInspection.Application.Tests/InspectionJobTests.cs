using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.CollectSku;
using StackInspection.Application.Configuration;
using StackInspection.Application.Contracts;
using StackInspection.Application.Exceptions;
using StackInspection.Application.Jobs;
using StackInspection.Domain;
using StackInspection.Tests.Shared;

namespace StackInspection.Application.Tests;

public sealed class InspectionJobTests : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly InMemoryJobRepository _jobs = new();
    private readonly InMemoryPhotoStore _photos = new();
    private readonly QueueOptions _queue = new() { Enabled = true };
    private readonly InspectionGate _gate = new(Options.Create(new VisionOptions()));

    public void Dispose() => _gate.Dispose();

    private SubmitInspectionJobHandler Submit() =>
        new(_jobs, _photos, new StubCatalog(), Options.Create(_queue), Options.Create(new UploadOptions()));

    private GetInspectionJobHandler Get() => new(_jobs, Options.Create(_queue));

    private ProcessInspectionJobHandler Process(ICartonDetector? detector = null, int width = 3000) => new(
        _jobs,
        _photos,
        _gate,
        Build.Handler(new StubDecoder(width, width * 4 / 3), detector ?? new StubDetector(Cartons), new StubReader([])),
        Options.Create(_queue),
        NullLogger<ProcessInspectionJobHandler>.Instance);

    private static readonly CartonBox[] Cartons = [.. Enumerable.Range(0, 6).Select(i => Build.Carton(300 + (i % 2 * 410), 600 + (i / 2 * 310)))];

    private Task<InspectionJobResponse> SubmitPhotoAsync() => Submit().HandleAsync(new CollectSkuCommand(Build.Jpeg, ["68140913, 68410975"]), None);

    private sealed class ThrowingDetector(Func<Exception> exception) : ICartonDetector
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<CartonBox>> DetectAsync(VisionImage image, DetectionModel model, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromException<IReadOnlyList<CartonBox>>(exception());
        }
    }

    [Fact]
    public async Task Submit_ThreePhotos_ReportsPositionAndEstimate()
    {
        InspectionJobResponse first = await SubmitPhotoAsync();
        _ = await SubmitPhotoAsync();
        InspectionJobResponse third = await SubmitPhotoAsync();

        Assert.Equal((InspectionJobStatus.Queued, 0, 12), (first.Status, first.Position, first.EstimatedWaitSeconds));
        Assert.Equal((2, 36), (third.Position, third.EstimatedWaitSeconds));
        Assert.Equal(3, _photos.Count);
    }

    [Fact]
    public async Task Submit_QueueFull_IsRejectedAndPhotoDeleted()
    {
        _queue.MaxQueuedJobs = 1;
        await SubmitPhotoAsync();

        QueueUnavailableException error = await Assert.ThrowsAsync<QueueUnavailableException>(SubmitPhotoAsync);

        Assert.Equal(QueueErrorCodes.Full, error.Code);
        Assert.Equal(1, _photos.Count);
    }

    [Fact]
    public async Task Submit_LowDisk_IsRejected()
    {
        _photos.FreeDiskMb = _queue.MinFreeDiskMb - 1;

        Assert.Equal(QueueErrorCodes.Full, (await Assert.ThrowsAsync<QueueUnavailableException>(SubmitPhotoAsync)).Code);
    }

    [Fact]
    public async Task Submit_Disabled_IsRejected()
    {
        _queue.Enabled = false;

        Assert.Equal(QueueErrorCodes.Disabled, (await Assert.ThrowsAsync<QueueUnavailableException>(SubmitPhotoAsync)).Code);
    }

    [Fact]
    public async Task Submit_InvalidPhotoOrModel_IsRejectedBeforeQueueing()
    {
        await Assert.ThrowsAsync<RequestValidationException>(() => Submit().HandleAsync(new CollectSkuCommand(new byte[] { 1, 2, 3 }, []), None));
        await Assert.ThrowsAsync<RequestValidationException>(() => Submit().HandleAsync(new CollectSkuCommand(Build.Jpeg, [], "tidak-ada"), None));

        Assert.False(await _jobs.HasQueuedAsync(None));
        Assert.Equal(0, _photos.Count);
    }

    [Fact]
    public async Task Submit_DatabaseError_DeletesPhoto()
    {
        InMemoryJobRepository broken = new();
        SubmitInspectionJobHandler submit = new(
            new FailingAddRepository(broken), _photos, new StubCatalog(), Options.Create(_queue), Options.Create(new UploadOptions()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => submit.HandleAsync(new CollectSkuCommand(Build.Jpeg, []), None));

        Assert.Equal(0, _photos.Count);
    }

    [Fact]
    public async Task Process_ValidPhoto_SavesResultAndDeletesPhoto()
    {
        InspectionJobResponse submitted = await SubmitPhotoAsync();

        Assert.True(await Process().ProcessNextAsync(None));
        Assert.False(await Process().ProcessNextAsync(None));

        InspectionJobResponse job = await Get().HandleAsync(submitted.JobId, None);
        Assert.Equal((InspectionJobStatus.Succeeded, 1), (job.Status, job.Attempt));
        Assert.Equal(6, job.Result!.Cells.Count);
        Assert.Null(job.Position);
        Assert.Null(job.Error);
        Assert.NotNull(job.FinishedAt);
        Assert.Equal(0, _photos.Count);
    }

    [Fact]
    public async Task Process_TwoJobs_OldestFirst()
    {
        InspectionJobResponse first = await SubmitPhotoAsync();
        InspectionJobResponse second = await SubmitPhotoAsync();

        await Process().ProcessNextAsync(None);

        Assert.Equal(InspectionJobStatus.Succeeded, (await Get().HandleAsync(first.JobId, None)).Status);
        Assert.Equal((InspectionJobStatus.Queued, 0), ((await Get().HandleAsync(second.JobId, None)) is { } j ? (j.Status, j.Position) : default));
    }

    [Fact]
    public async Task Process_LowResolutionPhoto_FailsWithoutRetry()
    {
        InspectionJobResponse submitted = await SubmitPhotoAsync();

        await Process(width: 640).ProcessNextAsync(None);

        InspectionJobResponse job = await Get().HandleAsync(submitted.JobId, None);
        Assert.Equal((InspectionJobStatus.Failed, 1), (job.Status, job.Attempt));
        Assert.Equal((422, PhotoNotInspectableException.Code, PhotoRejectReasons.ResolutionTooLow), (job.Error!.Status, job.Error.Code, job.Error.Reason));
        Assert.Null(job.Result);
        Assert.Equal(0, _photos.Count);
    }

    [Fact]
    public async Task Process_UnexpectedErrorOnce_SucceedsOnSecondAttempt()
    {
        InspectionJobResponse submitted = await SubmitPhotoAsync();

        await Process(new ThrowingDetector(() => new InvalidOperationException("rusak"))).ProcessNextAsync(None);
        Assert.Equal(InspectionJobStatus.Queued, (await Get().HandleAsync(submitted.JobId, None)).Status);
        Assert.Equal(1, _photos.Count);
        await Process().ProcessNextAsync(None);

        InspectionJobResponse job = await Get().HandleAsync(submitted.JobId, None);
        Assert.Equal((InspectionJobStatus.Succeeded, 2), (job.Status, job.Attempt));
    }

    [Fact]
    public async Task Process_UnexpectedErrorEveryTime_FailsAfterMaxAttemptsWithoutLeakingDetails()
    {
        InspectionJobResponse submitted = await SubmitPhotoAsync();
        ThrowingDetector detector = new(() => new InvalidOperationException("detail internal"));

        while (await Process(detector).ProcessNextAsync(None))
        {
        }

        InspectionJobResponse job = await Get().HandleAsync(submitted.JobId, None);
        Assert.Equal(2, detector.Calls);
        Assert.Equal((InspectionJobStatus.Failed, QueueErrorCodes.ProcessingFailed), (job.Status, job.Error!.Code));
        Assert.DoesNotContain("internal", job.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, _photos.Count);
    }

    [Fact]
    public async Task Process_PhotoMissing_Fails()
    {
        InspectionJobResponse submitted = await SubmitPhotoAsync();
        _photos.Delete($"{submitted.JobId:N}.img");

        await Process().ProcessNextAsync(None);

        Assert.Equal(QueueErrorCodes.PhotoMissing, (await Get().HandleAsync(submitted.JobId, None)).Error!.Code);
    }

    [Fact]
    public async Task Process_ApplicationStops_ReturnsJobToQueueWithoutCountingAttempt()
    {
        InspectionJobResponse submitted = await SubmitPhotoAsync();
        using CancellationTokenSource stopping = new();
        ThrowingDetector detector = new(() =>
        {
            stopping.Cancel();
            return new OperationCanceledException(stopping.Token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Process(detector).ProcessNextAsync(stopping.Token));

        InspectionJobResponse job = await Get().HandleAsync(submitted.JobId, None);
        Assert.Equal((InspectionJobStatus.Queued, 0), (job.Status, job.Attempt));
        Assert.Equal(1, _photos.Count);
        Assert.NotNull(_gate.TryEnter()); // giliran dilepas
    }

    [Fact]
    public async Task Process_WaitsForGateHeldByDirectEndpoint()
    {
        InspectionJobResponse submitted = await SubmitPhotoAsync();
        IDisposable direct = _gate.TryEnter()!;

        Task<bool> processing = Process().ProcessNextAsync(None);
        await Task.Delay(100);
        Assert.False(processing.IsCompleted);
        Assert.Equal(InspectionJobStatus.Queued, (await Get().HandleAsync(submitted.JobId, None)).Status);
        direct.Dispose();

        Assert.True(await processing.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Clean_StuckJob_IsRequeuedThenFailedWhenAttemptsExhausted()
    {
        _queue.StuckAfterMinutes = 0; // di bawah batas validasi: semua job processing langsung dianggap macet
        CleanInspectionJobsHandler clean = new(_jobs, _photos, Options.Create(_queue), NullLogger<CleanInspectionJobsHandler>.Instance);
        InspectionJobResponse submitted = await SubmitPhotoAsync();

        await _jobs.ClaimNextAsync(None);
        await Task.Delay(5);
        await clean.HandleAsync(None);
        Assert.Equal(InspectionJobStatus.Queued, (await Get().HandleAsync(submitted.JobId, None)).Status);

        await _jobs.ClaimNextAsync(None);
        await Task.Delay(5);
        await clean.HandleAsync(None);
        InspectionJobResponse job = await Get().HandleAsync(submitted.JobId, None);
        Assert.Equal((InspectionJobStatus.Failed, QueueErrorCodes.ProcessingFailed), (job.Status, job.Error!.Code));
    }

    [Fact]
    public async Task GetMany_KeepsOrderSkipsUnknownAndOmitsResult()
    {
        InspectionJobResponse first = await SubmitPhotoAsync();
        InspectionJobResponse second = await SubmitPhotoAsync();
        await Process().ProcessNextAsync(None);

        IReadOnlyList<InspectionJobResponse> jobs = await Get().HandleManyAsync($"{second.JobId}, {Guid.NewGuid()},{first.JobId}", None);

        Assert.Equal([second.JobId, first.JobId], jobs.Select(j => j.JobId));
        Assert.All(jobs, j => Assert.Null(j.Result));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" , ")]
    [InlineData("bukan-guid")]
    public async Task GetMany_InvalidIds_IsRejected(string? ids) =>
        await Assert.ThrowsAsync<RequestValidationException>(() => Get().HandleManyAsync(ids, None));

    [Fact]
    public async Task GetMany_TooManyIds_IsRejected() => await Assert.ThrowsAsync<RequestValidationException>(
        () => Get().HandleManyAsync(string.Join(',', Enumerable.Range(0, 51).Select(_ => Guid.NewGuid())), None));

    [Fact]
    public async Task Get_UnknownJob_Throws() =>
        await Assert.ThrowsAsync<InspectionJobNotFoundException>(() => Get().HandleAsync(Guid.NewGuid(), None));

    /// <summary>Hanya INSERT yang gagal (database mati setelah foto tersimpan).</summary>
    private sealed class FailingAddRepository(IInspectionJobRepository inner) : IInspectionJobRepository
    {
        public Task<InspectionJobSnapshot?> TryAddAsync(InspectionJob job, int maxQueued, CancellationToken cancellationToken) =>
            Task.FromException<InspectionJobSnapshot?>(new InvalidOperationException("db"));

        public Task<double?> GetAverageDurationMsAsync(CancellationToken cancellationToken) => inner.GetAverageDurationMsAsync(cancellationToken);

        public Task<InspectionJobSnapshot?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<InspectionJobSnapshot>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> HasQueuedAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<InspectionJob?> ClaimNextAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> CompleteAsync(Guid id, int attempt, string resultJson, int durationMs, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> FailAsync(Guid id, int attempt, string errorJson, int durationMs, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> RequeueAsync(Guid id, int attempt, bool countAttempt, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RecoveredInspectionJob>> RecoverStuckAsync(TimeSpan stuckAfter, int maxAttempts, string errorJson, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> DeleteFinishedAsync(TimeSpan retention, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<string>> GetActiveImagePathsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
