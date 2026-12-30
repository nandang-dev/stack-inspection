namespace StackInspection.Application.Jobs;

/// <summary>Nilai kolom <c>inspection_job.status</c>.</summary>
public static class InspectionJobStatus
{
    public const string Queued = "queued";
    public const string Processing = "processing";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}

/// <summary>Baris tabel <c>inspection_job</c>; nama property = nama kolom (<c>created_at</c> ↔ <c>CreatedAt</c>). Waktu dalam UTC.</summary>
public sealed class InspectionJob
{
    public Guid Id { get; init; }

    public string Status { get; init; } = InspectionJobStatus.Queued;

    public string? Model { get; init; }

    public string[] CandidateSkus { get; init; } = [];

    public string? ImagePath { get; init; }

    /// <summary>JSON <c>CollectSkuResponse</c>.</summary>
    public string? Result { get; init; }

    /// <summary>JSON <c>InspectionJobErrorDto</c>.</summary>
    public string? Error { get; init; }

    public int AttemptCount { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime? StartedAt { get; init; }

    public DateTime? FinishedAt { get; init; }

    public int? DurationMs { get; init; }
}

/// <summary>Job beserta jumlah job di depannya (yang sedang diproses + yang antre lebih dulu); hanya berarti saat <c>queued</c>.</summary>
public sealed record InspectionJobSnapshot(InspectionJob Job, int JobsAhead);

/// <summary>Job macet yang dipulihkan: <c>queued</c> lagi, atau <c>failed</c> jika percobaannya habis.</summary>
public sealed record RecoveredInspectionJob(Guid Id, bool Failed);
