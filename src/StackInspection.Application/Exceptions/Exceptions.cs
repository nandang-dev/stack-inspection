namespace StackInspection.Application.Exceptions;

/// <summary>Request tidak valid (HTTP 400). <see cref="Errors"/> berisi pesan per field.</summary>
public sealed class RequestValidationException : Exception
{
    public RequestValidationException(IReadOnlyDictionary<string, string[]> errors)
        : base("Request tidak valid.")
    {
        Errors = errors;
    }

    public RequestValidationException(string field, string message)
        : this(new Dictionary<string, string[]> { [field] = [message] })
    {
    }

    public IReadOnlyDictionary<string, string[]> Errors { get; }
}

/// <summary>Gambar tidak bisa dibaca (HTTP 400).</summary>
public sealed class InvalidImageException : Exception
{
    public InvalidImageException(string message)
        : base(message)
    {
    }
}

/// <summary>Kode alasan foto ditolak.</summary>
public static class PhotoRejectReasons
{
    public const string ResolutionTooLow = "PHOTO_RESOLUTION_TOO_LOW";
    public const string CameraOverlayDetected = "CAMERA_OVERLAY_DETECTED";
    public const string NoCartonDetected = "NO_CARTON_DETECTED";

    /// <summary>Ditolak gate cepat tanpa alasan spesifik (gate yang menolak hanya dicatat di log).</summary>
    public const string FastRejected = "FAST_REJECTED";
}

/// <summary>Foto tidak layak dinilai (HTTP 422, code PHOTO_NOT_INSPECTABLE).</summary>
public sealed class PhotoNotInspectableException : Exception
{
    public const string Code = "PHOTO_NOT_INSPECTABLE";

    public PhotoNotInspectableException(string reason, string detail)
        : base(detail)
    {
        Reason = reason;
    }

    public string Reason { get; }
}

/// <summary>Kode error antrean inspeksi.</summary>
public static class QueueErrorCodes
{
    /// <summary><c>Queue:Enabled</c> = false.</summary>
    public const string Disabled = "QUEUE_DISABLED";

    /// <summary>Antrean penuh atau disk hampir habis.</summary>
    public const string Full = "QUEUE_FULL";

    /// <summary>Database antrean tidak bisa dihubungi.</summary>
    public const string Unavailable = "QUEUE_UNAVAILABLE";

    public const string JobNotFound = "JOB_NOT_FOUND";

    /// <summary>Error job: foto hilang dari penyimpanan sebelum diproses.</summary>
    public const string PhotoMissing = "JOB_PHOTO_MISSING";

    /// <summary>Error job: gagal karena kesalahan server setelah semua percobaan.</summary>
    public const string ProcessingFailed = "JOB_PROCESSING_FAILED";
}

/// <summary>Antrean tidak bisa menerima/melayani request (HTTP 503).</summary>
public sealed class QueueUnavailableException : Exception
{
    public QueueUnavailableException(string code, string detail)
        : base(detail)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Job tidak ada (HTTP 404).</summary>
public sealed class InspectionJobNotFoundException : Exception
{
    public InspectionJobNotFoundException(Guid jobId)
        : base($"Job {jobId} tidak ditemukan atau sudah dihapus karena melewati masa simpan.")
    {
    }
}
