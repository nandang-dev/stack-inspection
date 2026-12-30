using Dapper;
using Npgsql;
using StackInspection.Application.Jobs;
using StackInspection.Infrastructure.Jobs;

namespace StackInspection.Infrastructure.Tests;

/// <summary>
/// Test yang butuh PostgreSQL; dilewati jika <c>TEST_STACK_INSPECTION_DB</c> (connection string database KOSONG khusus
/// test) tidak diatur.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "TEST_STACK_INSPECTION_DB";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"{Variable} tidak diatur";
        }
    }
}

/// <summary>Setiap test memakai schema sendiri yang dibuat dari script SQL asli lalu dihapus.</summary>
public sealed class PostgresInspectionJobRepositoryTests : IAsyncLifetime
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly string _schema = $"test_{Guid.NewGuid():N}";
    private NpgsqlDataSource _db = null!;
    private PostgresInspectionJobRepository _jobs = null!;

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable) is not { Length: > 0 } connection)
        {
            return;
        }

        _db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connection) { SearchPath = _schema });
        await ExecuteAsync($"CREATE SCHEMA {_schema}");
        await ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "001-create-inspection-job.sql")));
        _jobs = new PostgresInspectionJobRepository(new Lazy<NpgsqlDataSource>(_db));
    }

    public async Task DisposeAsync()
    {
        if (_db is not null)
        {
            await ExecuteAsync($"DROP SCHEMA {_schema} CASCADE");
            await _db.DisposeAsync();
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using NpgsqlConnection connection = await _db.OpenConnectionAsync();
        await connection.ExecuteAsync(sql);
    }

    private async Task<Guid> AddAsync()
    {
        Guid id = Guid.NewGuid();
        Assert.NotNull(await _jobs.TryAddAsync(
            new InspectionJob { Id = id, Model = "carton-v1", CandidateSkus = ["68140913", "68410975"], ImagePath = $"{id:N}.img" }, 100, None));
        return id;
    }

    [PostgresFact]
    public async Task AddClaimComplete_RoundTripsAllColumns()
    {
        Guid id = await AddAsync();
        InspectionJob claimed = (await _jobs.ClaimNextAsync(None))!;

        Assert.Equal((id, "processing", 1, "carton-v1", $"{id:N}.img"), (claimed.Id, claimed.Status, claimed.AttemptCount, claimed.Model, claimed.ImagePath));
        Assert.Equal(["68140913", "68410975"], claimed.CandidateSkus);
        Assert.True(await _jobs.CompleteAsync(id, 1, """{"rowCount":3}""", 1500, None));

        InspectionJob done = (await _jobs.GetAsync(id, None))!.Job;
        Assert.Equal(("succeeded", 1500, null, null), (done.Status, done.DurationMs, done.ImagePath, done.Error));
        Assert.Contains("rowCount", done.Result, StringComparison.Ordinal);
        Assert.NotNull(done.FinishedAt);
        Assert.InRange(done.CreatedAt, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(1500, await _jobs.GetAverageDurationMsAsync(None));
        Assert.Null(Assert.Single(await _jobs.GetManyAsync([id, Guid.NewGuid()], None)).Job.Result);
    }

    [PostgresFact]
    public async Task ClaimNext_InParallel_NeverReturnsSameJobTwice()
    {
        for (int i = 0; i < 40; i++)
        {
            await AddAsync();
        }

        InspectionJob?[] claimed = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => Task.Run(() => _jobs.ClaimNextAsync(None))));

        Guid[] ids = [.. claimed.OfType<InspectionJob>().Select(j => j.Id)];
        Assert.Equal(40, ids.Length);
        Assert.Equal(40, ids.Distinct().Count());
    }

    [PostgresFact]
    public async Task JobsAhead_CountsProcessingAndOlderQueued()
    {
        Guid first = await AddAsync();
        Guid second = await AddAsync();
        Guid third = await AddAsync();
        Assert.Equal(first, (await _jobs.ClaimNextAsync(None))!.Id);

        Assert.Equal(0, (await _jobs.GetAsync(first, None))!.JobsAhead);
        Assert.Equal(1, (await _jobs.GetAsync(second, None))!.JobsAhead);
        Assert.Equal(2, (await _jobs.GetAsync(third, None))!.JobsAhead);
    }

    [PostgresFact]
    public async Task TryAdd_QueueFull_ReturnsNull()
    {
        await AddAsync();

        Assert.Null(await _jobs.TryAddAsync(new InspectionJob { Id = Guid.NewGuid() }, 1, None));
    }

    [PostgresFact]
    public async Task Requeue_StaleAttemptCannotOverwriteNewAttempt()
    {
        Guid id = await AddAsync();
        await _jobs.ClaimNextAsync(None);
        Assert.True(await _jobs.RequeueAsync(id, 1, countAttempt: true, None));
        Assert.Equal(2, (await _jobs.ClaimNextAsync(None))!.AttemptCount);

        Assert.False(await _jobs.CompleteAsync(id, 1, "{}", 1, None));
        Assert.False(await _jobs.FailAsync(id, 1, "{}", 1, None));
        Assert.True(await _jobs.RequeueAsync(id, 2, countAttempt: false, None));
        Assert.Equal(("queued", 1), (await _jobs.GetAsync(id, None))!.Job is { } job ? (job.Status, job.AttemptCount) : default);
    }

    [PostgresFact]
    public async Task RecoverStuck_RequeuesThenFailsWhenAttemptsExhausted()
    {
        Guid id = await AddAsync();
        await _jobs.ClaimNextAsync(None);
        Assert.Empty(await _jobs.RecoverStuckAsync(TimeSpan.FromMinutes(5), 2, "{}", None));

        await ExecuteAsync("UPDATE inspection_job SET started_at = now() - interval '6 minutes'");
        Assert.Equal([new RecoveredInspectionJob(id, false)], await _jobs.RecoverStuckAsync(TimeSpan.FromMinutes(5), 2, "{}", None));
        Assert.Contains($"{id:N}.img", await _jobs.GetActiveImagePathsAsync(None));

        await _jobs.ClaimNextAsync(None);
        await ExecuteAsync("UPDATE inspection_job SET started_at = now() - interval '6 minutes'");
        Assert.Equal([new RecoveredInspectionJob(id, true)], await _jobs.RecoverStuckAsync(TimeSpan.FromMinutes(5), 2, """{"status":500}""", None));
        InspectionJob failed = (await _jobs.GetAsync(id, None))!.Job;
        Assert.Equal("failed", failed.Status);
        Assert.NotNull(failed.Error);
        Assert.Empty(await _jobs.GetActiveImagePathsAsync(None));
    }

    [PostgresFact]
    public async Task DeleteFinished_OnlyRemovesOldFinishedJobs()
    {
        Guid old = await AddAsync();
        await _jobs.ClaimNextAsync(None);
        await _jobs.CompleteAsync(old, 1, "{}", 1, None);
        await ExecuteAsync("UPDATE inspection_job SET finished_at = now() - interval '4 days', created_at = now() - interval '4 days'");
        Guid queued = await AddAsync();
        await ExecuteAsync("UPDATE inspection_job SET created_at = now() - interval '4 days'");

        Assert.Equal(1, await _jobs.DeleteFinishedAsync(TimeSpan.FromDays(3), None));
        Assert.Null(await _jobs.GetAsync(old, None));
        Assert.NotNull(await _jobs.GetAsync(queued, None));
    }
}
