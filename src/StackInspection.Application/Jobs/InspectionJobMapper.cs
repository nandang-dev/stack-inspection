using System.Text.Json;
using System.Text.Json.Serialization;
using StackInspection.Application.Contracts;

namespace StackInspection.Application.Jobs;

/// <summary>Entity <see cref="InspectionJob"/> → DTO, dan format JSON kolom <c>result</c>/<c>error</c> (sama dengan JSON API).</summary>
public static class InspectionJobMapper
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static InspectionJobResponse ToResponse(InspectionJobSnapshot snapshot, double averageSeconds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        InspectionJob job = snapshot.Job;
        bool queued = job.Status == InspectionJobStatus.Queued;
        return new InspectionJobResponse
        {
            JobId = job.Id,
            Status = job.Status,
            Position = queued ? snapshot.JobsAhead : null,
            EstimatedWaitSeconds = queued ? (int)Math.Ceiling((snapshot.JobsAhead + 1) * averageSeconds) : null,
            Attempt = job.AttemptCount,
            CreatedAt = Utc(job.CreatedAt),
            StartedAt = job.StartedAt is DateTime started ? Utc(started) : null,
            FinishedAt = job.FinishedAt is DateTime finished ? Utc(finished) : null,
            Result = Deserialize<CollectSkuResponse>(job.Result),
            Error = Deserialize<InspectionJobErrorDto>(job.Error),
        };
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static T? Deserialize<T>(string? json)
        where T : class => json is null ? null : JsonSerializer.Deserialize<T>(json, Json);
}
