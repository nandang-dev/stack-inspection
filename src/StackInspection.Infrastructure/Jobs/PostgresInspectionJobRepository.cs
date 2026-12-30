using System.Data.Common;
using Dapper;
using Npgsql;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Jobs;

namespace StackInspection.Infrastructure.Jobs;

/// <summary>Antrean di PostgreSQL (tabel <c>inspection_job</c>, <c>database/scripts</c>). Waktu memakai jam database.</summary>
public sealed class PostgresInspectionJobRepository : IInspectionJobRepository
{
    private const string StatusColumns =
        "j.id, j.status, j.model, j.candidate_skus, j.image_path, j.error, j.attempt_count, j.created_at, j.started_at, j.finished_at, j.duration_ms";

    private const string JobsAheadColumn = """
        CASE WHEN j.status = 'queued' THEN
          (SELECT count(*) FROM inspection_job p WHERE p.status = 'processing')
          + (SELECT count(*) FROM inspection_job q WHERE q.status = 'queued' AND (q.created_at, q.id) < (j.created_at, j.id))
        ELSE 0 END::int AS jobs_ahead
        """;

    private readonly Lazy<NpgsqlDataSource> _dataSource;

    static PostgresInspectionJobRepository()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true; // created_at ↔ CreatedAt
    }

    public PostgresInspectionJobRepository(Lazy<NpgsqlDataSource> dataSource)
    {
        _dataSource = dataSource;
    }

    public async Task<InspectionJobSnapshot?> TryAddAsync(InspectionJob job, int maxQueued, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        const string sql = """
            INSERT INTO inspection_job (id, model, candidate_skus, image_path)
            SELECT @Id, @Model, @CandidateSkus, @ImagePath
            WHERE (SELECT count(*) FROM inspection_job WHERE status = 'queued') < @MaxQueued
            """;
        int added = await ExecuteAsync(
            sql, new { job.Id, job.Model, job.CandidateSkus, job.ImagePath, MaxQueued = maxQueued }, cancellationToken).ConfigureAwait(false);
        return added == 0 ? null : await GetAsync(job.Id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<InspectionJobSnapshot?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        (await QueryJobsAsync(
            $"SELECT {StatusColumns}, j.result, {JobsAheadColumn} FROM inspection_job j WHERE j.id = @Id", new { Id = id }, cancellationToken)
            .ConfigureAwait(false)).SingleOrDefault();

    public Task<IReadOnlyList<InspectionJobSnapshot>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        QueryJobsAsync(
            $"SELECT {StatusColumns}, {JobsAheadColumn} FROM inspection_job j WHERE j.id = ANY(@Ids)", new { Ids = ids.ToArray() }, cancellationToken);

    public Task<double?> GetAverageDurationMsAsync(CancellationToken cancellationToken) =>
        ScalarAsync<double?>(
            """
            SELECT avg(duration_ms)::float8
            FROM (SELECT duration_ms FROM inspection_job WHERE status = 'succeeded' ORDER BY finished_at DESC LIMIT 20) recent
            """,
            null,
            cancellationToken);

    public Task<bool> HasQueuedAsync(CancellationToken cancellationToken) =>
        ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM inspection_job WHERE status = 'queued')", null, cancellationToken);

    public async Task<InspectionJob?> ClaimNextAsync(CancellationToken cancellationToken)
    {
        const string sql = $"""
            UPDATE inspection_job j
            SET status = 'processing', started_at = now(), attempt_count = j.attempt_count + 1
            WHERE j.id = (SELECT id FROM inspection_job WHERE status = 'queued'
                          ORDER BY created_at, id FOR UPDATE SKIP LOCKED LIMIT 1)
            RETURNING {StatusColumns}
            """;
        await using DbConnection connection = await _dataSource.Value.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection
            .QuerySingleOrDefaultAsync<InspectionJob>(new CommandDefinition(sql, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    public Task<bool> CompleteAsync(Guid id, int attempt, string resultJson, int durationMs, CancellationToken cancellationToken) =>
        UpdateAttemptAsync(
            """
            status = 'succeeded', result = CAST(@Json AS jsonb), error = NULL, image_path = NULL,
            finished_at = now(), duration_ms = @DurationMs
            """,
            new { Id = id, Attempt = attempt, Json = resultJson, DurationMs = durationMs },
            cancellationToken);

    public Task<bool> FailAsync(Guid id, int attempt, string errorJson, int durationMs, CancellationToken cancellationToken) =>
        UpdateAttemptAsync(
            """
            status = 'failed', error = CAST(@Json AS jsonb), image_path = NULL,
            finished_at = now(), duration_ms = @DurationMs
            """,
            new { Id = id, Attempt = attempt, Json = errorJson, DurationMs = durationMs },
            cancellationToken);

    public Task<bool> RequeueAsync(Guid id, int attempt, bool countAttempt, CancellationToken cancellationToken) =>
        UpdateAttemptAsync(
            "status = 'queued', started_at = NULL, attempt_count = CASE WHEN @CountAttempt THEN attempt_count ELSE attempt_count - 1 END",
            new { Id = id, Attempt = attempt, CountAttempt = countAttempt },
            cancellationToken);

    public async Task<IReadOnlyList<RecoveredInspectionJob>> RecoverStuckAsync(
        TimeSpan stuckAfter, int maxAttempts, string errorJson, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE inspection_job
            SET status = CASE WHEN attempt_count < @MaxAttempts THEN 'queued' ELSE 'failed' END,
                error = CASE WHEN attempt_count < @MaxAttempts THEN NULL ELSE CAST(@Error AS jsonb) END,
                image_path = CASE WHEN attempt_count < @MaxAttempts THEN image_path END,
                finished_at = CASE WHEN attempt_count < @MaxAttempts THEN NULL ELSE now() END,
                started_at = CASE WHEN attempt_count < @MaxAttempts THEN NULL ELSE started_at END
            WHERE status = 'processing' AND started_at < now() - @StuckAfter
            RETURNING id, status = 'failed' AS failed
            """;
        await using DbConnection connection = await _dataSource.Value.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return (await connection
            .QueryAsync<RecoveredInspectionJob>(new CommandDefinition(
                sql, new { MaxAttempts = maxAttempts, Error = errorJson, StuckAfter = stuckAfter }, cancellationToken: cancellationToken))
            .ConfigureAwait(false)).AsList();
    }

    public Task<int> DeleteFinishedAsync(TimeSpan retention, CancellationToken cancellationToken) =>
        ExecuteAsync(
            "DELETE FROM inspection_job WHERE status IN ('succeeded', 'failed') AND finished_at < now() - @Retention",
            new { Retention = retention },
            cancellationToken);

    public async Task<IReadOnlyCollection<string>> GetActiveImagePathsAsync(CancellationToken cancellationToken)
    {
        await using DbConnection connection = await _dataSource.Value.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return (await connection
            .QueryAsync<string>(new CommandDefinition(
                "SELECT image_path FROM inspection_job WHERE image_path IS NOT NULL", cancellationToken: cancellationToken))
            .ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Hanya percobaan yang masih berlaku yang boleh mengubah job (proses lama tidak menimpa percobaan baru).</summary>
    private async Task<bool> UpdateAttemptAsync(string set, object parameters, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            $"UPDATE inspection_job SET {set} WHERE id = @Id AND status = 'processing' AND attempt_count = @Attempt",
            parameters,
            cancellationToken).ConfigureAwait(false) == 1;

    private async Task<IReadOnlyList<InspectionJobSnapshot>> QueryJobsAsync(string sql, object parameters, CancellationToken cancellationToken)
    {
        await using DbConnection connection = await _dataSource.Value.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return (await connection
            .QueryAsync<InspectionJob, int, InspectionJobSnapshot>(
                new CommandDefinition(sql, parameters, cancellationToken: cancellationToken),
                (job, jobsAhead) => new InspectionJobSnapshot(job, jobsAhead),
                splitOn: "jobs_ahead")
            .ConfigureAwait(false)).AsList();
    }

    private async Task<int> ExecuteAsync(string sql, object? parameters, CancellationToken cancellationToken)
    {
        await using DbConnection connection = await _dataSource.Value.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private async Task<T?> ScalarAsync<T>(string sql, object? parameters, CancellationToken cancellationToken)
    {
        await using DbConnection connection = await _dataSource.Value.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteScalarAsync<T>(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}
