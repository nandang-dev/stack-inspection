using StackInspection.Application.Abstractions;
using StackInspection.Application.Jobs;

namespace StackInspection.Tests.Shared;

/// <summary>Antrean di memori dengan aturan yang sama dengan repository PostgreSQL (diuji terpisah di Infrastructure.Tests).</summary>
internal sealed class InMemoryJobRepository : IInspectionJobRepository
{
    private readonly object _lock = new();
    private readonly List<InspectionJob> _jobs = [];

    public Exception? FailWith { get; set; }

    public Task<InspectionJobSnapshot?> TryAddAsync(InspectionJob job, int maxQueued, CancellationToken cancellationToken) => Run(() =>
    {
        if (_jobs.Count(j => j.Status == InspectionJobStatus.Queued) >= maxQueued)
        {
            return null;
        }

        _jobs.Add(Copy(job, InspectionJobStatus.Queued, createdAt: DateTime.UtcNow));
        return Snapshot(_jobs[^1]);
    });

    public Task<InspectionJobSnapshot?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        Run(() => _jobs.Find(j => j.Id == id) is InspectionJob job ? Snapshot(job) : null);

    public Task<IReadOnlyList<InspectionJobSnapshot>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        Run<IReadOnlyList<InspectionJobSnapshot>>(() => [.. _jobs.Where(j => ids.Contains(j.Id)).Select(j => Snapshot(Copy(j, j.Status, result: null)))]);

    public Task<double?> GetAverageDurationMsAsync(CancellationToken cancellationToken) =>
        Run(() => _jobs.Where(j => j.Status == InspectionJobStatus.Succeeded).Average(j => (double?)j.DurationMs));

    public Task<bool> HasQueuedAsync(CancellationToken cancellationToken) => Run(() => _jobs.Exists(j => j.Status == InspectionJobStatus.Queued));

    public Task<InspectionJob?> ClaimNextAsync(CancellationToken cancellationToken) => Run(() =>
    {
        int index = _jobs.FindIndex(j => j.Status == InspectionJobStatus.Queued);
        return index < 0
            ? null
            : _jobs[index] = Copy(_jobs[index], InspectionJobStatus.Processing, attempt: _jobs[index].AttemptCount + 1, startedAt: DateTime.UtcNow);
    });

    public Task<bool> CompleteAsync(Guid id, int attempt, string resultJson, int durationMs, CancellationToken cancellationToken) =>
        Update(id, attempt, j => Finish(j, InspectionJobStatus.Succeeded, resultJson, null, durationMs));

    public Task<bool> FailAsync(Guid id, int attempt, string errorJson, int durationMs, CancellationToken cancellationToken) =>
        Update(id, attempt, j => Finish(j, InspectionJobStatus.Failed, null, errorJson, durationMs));

    public Task<bool> RequeueAsync(Guid id, int attempt, bool countAttempt, CancellationToken cancellationToken) =>
        Update(id, attempt, j => Copy(j, InspectionJobStatus.Queued, attempt: countAttempt ? attempt : attempt - 1));

    public Task<IReadOnlyList<RecoveredInspectionJob>> RecoverStuckAsync(
        TimeSpan stuckAfter, int maxAttempts, string errorJson, CancellationToken cancellationToken) => Run<IReadOnlyList<RecoveredInspectionJob>>(() =>
    {
        List<RecoveredInspectionJob> recovered = [];
        for (int i = 0; i < _jobs.Count; i++)
        {
            InspectionJob job = _jobs[i];
            if (job.Status == InspectionJobStatus.Processing && job.StartedAt < DateTime.UtcNow - stuckAfter)
            {
                bool failed = job.AttemptCount >= maxAttempts;
                _jobs[i] = failed ? Finish(job, InspectionJobStatus.Failed, null, errorJson, null) : Copy(job, InspectionJobStatus.Queued);
                recovered.Add(new RecoveredInspectionJob(job.Id, failed));
            }
        }

        return recovered;
    });

    public Task<int> DeleteFinishedAsync(TimeSpan retention, CancellationToken cancellationToken) =>
        Run(() => _jobs.RemoveAll(j => j.FinishedAt < DateTime.UtcNow - retention));

    public Task<IReadOnlyCollection<string>> GetActiveImagePathsAsync(CancellationToken cancellationToken) =>
        Run<IReadOnlyCollection<string>>(() => [.. _jobs.Select(j => j.ImagePath).OfType<string>()]);

    private static InspectionJob Finish(InspectionJob job, string status, string? result, string? error, int? durationMs) => new()
    {
        Id = job.Id, Status = status, Model = job.Model, CandidateSkus = job.CandidateSkus, Result = result, Error = error,
        AttemptCount = job.AttemptCount, CreatedAt = job.CreatedAt, StartedAt = job.StartedAt, FinishedAt = DateTime.UtcNow, DurationMs = durationMs,
    };

    private static InspectionJob Copy(
        InspectionJob job, string status, int? attempt = null, DateTime? createdAt = null, DateTime? startedAt = null, string? result = null) => new()
    {
        Id = job.Id, Status = status, Model = job.Model, CandidateSkus = job.CandidateSkus, ImagePath = job.ImagePath, Result = result, Error = job.Error,
        AttemptCount = attempt ?? job.AttemptCount, CreatedAt = createdAt ?? job.CreatedAt, StartedAt = startedAt, FinishedAt = job.FinishedAt,
        DurationMs = job.DurationMs,
    };

    private InspectionJobSnapshot Snapshot(InspectionJob job) => new(
        job,
        job.Status != InspectionJobStatus.Queued
            ? 0
            : _jobs.Count(j => j.Status == InspectionJobStatus.Processing)
                + _jobs.TakeWhile(j => j.Id != job.Id).Count(j => j.Status == InspectionJobStatus.Queued));

    private Task<bool> Update(Guid id, int attempt, Func<InspectionJob, InspectionJob> change) => Run(() =>
    {
        int index = _jobs.FindIndex(j => j.Id == id && j.Status == InspectionJobStatus.Processing && j.AttemptCount == attempt);
        if (index >= 0)
        {
            _jobs[index] = change(_jobs[index]);
        }

        return index >= 0;
    });

    private Task<T> Run<T>(Func<T> action)
    {
        if (FailWith is not null)
        {
            return Task.FromException<T>(FailWith);
        }

        lock (_lock)
        {
            return Task.FromResult(action());
        }
    }
}

internal sealed class InMemoryPhotoStore : IJobPhotoStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _photos = new();

    public long FreeDiskMb { get; set; } = 100_000;

    public int Count => _photos.Count;

    public Task<string> SaveAsync(Guid jobId, ReadOnlyMemory<byte> photo, CancellationToken cancellationToken)
    {
        _photos[$"{jobId:N}.img"] = photo.ToArray();
        return Task.FromResult($"{jobId:N}.img");
    }

    public Task<byte[]?> ReadAsync(string imagePath, CancellationToken cancellationToken) => Task.FromResult(_photos.GetValueOrDefault(imagePath));

    public void Delete(string imagePath) => _photos.TryRemove(imagePath, out _);

    public int DeleteOrphans(IReadOnlyCollection<string> active, TimeSpan olderThan) => 0;

    public long GetFreeDiskMb() => FreeDiskMb;
}
