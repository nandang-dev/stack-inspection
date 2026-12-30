using StackInspection.Application.Jobs;

namespace StackInspection.Application.Abstractions;

/// <summary>Akses tabel antrean <c>inspection_job</c>.</summary>
public interface IInspectionJobRepository
{
    /// <summary>Menambah job <c>queued</c>. <c>null</c> jika antrean sudah berisi <paramref name="maxQueued"/> job.</summary>
    Task<InspectionJobSnapshot?> TryAddAsync(InspectionJob job, int maxQueued, CancellationToken cancellationToken);

    Task<InspectionJobSnapshot?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Status banyak job tanpa <see cref="InspectionJob.Result"/>. Id yang tidak ada dilewati.</summary>
    Task<IReadOnlyList<InspectionJobSnapshot>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>Rata-rata durasi job sukses terakhir (ms); <c>null</c> jika belum ada.</summary>
    Task<double?> GetAverageDurationMsAsync(CancellationToken cancellationToken);

    Task<bool> HasQueuedAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Mengambil job tertua: status <c>processing</c> dan <see cref="InspectionJob.AttemptCount"/> + 1. Pengambilan
    /// paralel tidak pernah mendapat job yang sama.
    /// </summary>
    Task<InspectionJob?> ClaimNextAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Menyimpan hasil. false = percobaan <paramref name="attempt"/> sudah tidak berlaku (job dipulihkan dan diambil lagi).
    /// </summary>
    Task<bool> CompleteAsync(Guid id, int attempt, string resultJson, int durationMs, CancellationToken cancellationToken);

    /// <inheritdoc cref="CompleteAsync"/>
    Task<bool> FailAsync(Guid id, int attempt, string errorJson, int durationMs, CancellationToken cancellationToken);

    /// <summary>
    /// Mengembalikan job ke antrean. <paramref name="countAttempt"/> false = percobaan ini tidak dihitung (aplikasi berhenti).
    /// </summary>
    Task<bool> RequeueAsync(Guid id, int attempt, bool countAttempt, CancellationToken cancellationToken);

    Task<IReadOnlyList<RecoveredInspectionJob>> RecoverStuckAsync(
        TimeSpan stuckAfter, int maxAttempts, string errorJson, CancellationToken cancellationToken);

    /// <summary>Menghapus job selesai yang lebih tua dari <paramref name="retention"/>.</summary>
    Task<int> DeleteFinishedAsync(TimeSpan retention, CancellationToken cancellationToken);

    /// <summary>Nama file foto milik job yang belum selesai.</summary>
    Task<IReadOnlyCollection<string>> GetActiveImagePathsAsync(CancellationToken cancellationToken);
}

/// <summary>Penyimpanan sementara foto job.</summary>
public interface IJobPhotoStore
{
    /// <summary>Menyimpan foto dan mengembalikan nama filenya.</summary>
    Task<string> SaveAsync(Guid jobId, ReadOnlyMemory<byte> photo, CancellationToken cancellationToken);

    /// <summary><c>null</c> jika foto tidak ada.</summary>
    Task<byte[]?> ReadAsync(string imagePath, CancellationToken cancellationToken);

    void Delete(string imagePath);

    /// <summary>Menghapus foto yang lebih tua dari <paramref name="olderThan"/> dan tidak ada di <paramref name="active"/>.</summary>
    int DeleteOrphans(IReadOnlyCollection<string> active, TimeSpan olderThan);

    long GetFreeDiskMb();
}

/// <summary>
/// Pembatas jumlah proses vision yang berjalan bersamaan (<c>Vision:MaxConcurrentInspections</c>), dipakai bersama
/// oleh endpoint langsung (tidak menunggu, 429 jika sibuk) dan worker antrean (menunggu giliran).
/// </summary>
public interface IInspectionGate
{
    /// <summary><c>null</c> jika semua giliran terpakai. Dispose untuk melepas giliran.</summary>
    IDisposable? TryEnter();

    Task<IDisposable> EnterAsync(CancellationToken cancellationToken);
}
