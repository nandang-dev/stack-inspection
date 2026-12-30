namespace StackInspection.Application.Contracts;

/// <summary>Status satu job inspeksi foto di antrean.</summary>
public sealed class InspectionJobResponse
{
    /// <summary>ID job, dipakai untuk mengambil status dan hasil.</summary>
    public Guid JobId { get; init; }

    /// <summary>
    /// <c>queued</c> = menunggu giliran, <c>processing</c> = sedang diproses, <c>succeeded</c> = selesai (lihat
    /// <c>result</c>), <c>failed</c> = gagal (lihat <c>error</c>).
    /// </summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Jumlah job di depan job ini, termasuk yang sedang diproses. Hanya diisi saat <c>queued</c>.</summary>
    public int? Position { get; init; }

    /// <summary>
    /// Perkiraan detik sampai job ini <b>selesai</b>, dari rata-rata durasi job sukses terakhir. Hanya diisi saat <c>queued</c>.
    /// </summary>
    public int? EstimatedWaitSeconds { get; init; }

    /// <summary>Percobaan ke berapa (0 = belum pernah diproses).</summary>
    public int Attempt { get; init; }

    /// <summary>Waktu foto diterima (UTC).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Waktu percobaan terakhir mulai diproses (UTC).</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>Waktu job selesai atau gagal (UTC). Hasil disimpan selama <c>Queue:ResultRetentionDays</c> hari sejak waktu ini.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>
    /// Hasil Collect SKU, strukturnya sama dengan response <c>POST collect-sku</c>. Hanya diisi saat <c>succeeded</c>, dan
    /// tidak disertakan di endpoint status banyak job.
    /// </summary>
    public CollectSkuResponse? Result { get; init; }

    /// <summary>Penyebab gagal. Hanya diisi saat <c>failed</c>.</summary>
    public InspectionJobErrorDto? Error { get; init; }
}

/// <summary>Penyebab job gagal, isinya setara dengan body error <c>POST collect-sku</c>.</summary>
public sealed class InspectionJobErrorDto
{
    /// <summary>Kode HTTP yang setara di <c>collect-sku</c>: 400, 422, atau 500.</summary>
    public int Status { get; init; }

    /// <summary>
    /// <c>PHOTO_NOT_INSPECTABLE</c> (foto harus diambil ulang), <c>JOB_PHOTO_MISSING</c> atau <c>JOB_PROCESSING_FAILED</c>
    /// (kesalahan server, kirim ulang foto); <c>null</c> untuk 400.
    /// </summary>
    public string? Code { get; init; }

    /// <summary>Alasan foto ditolak, mis. <c>PHOTO_RESOLUTION_TOO_LOW</c>. Hanya untuk <c>PHOTO_NOT_INSPECTABLE</c>.</summary>
    public string? Reason { get; init; }

    /// <summary>Judul singkat.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Penjelasan yang bisa ditampilkan ke pengguna.</summary>
    public string? Detail { get; init; }

    /// <summary>Pesan per field, hanya untuk 400.</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }
}
