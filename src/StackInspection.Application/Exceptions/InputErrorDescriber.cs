using StackInspection.Application.Contracts;

namespace StackInspection.Application.Exceptions;

/// <summary>
/// Satu-satunya pemetaan error yang disebabkan input/foto. Dipakai endpoint langsung (ProblemDetails) dan worker antrean
/// (<c>inspection_job.error</c>) supaya klien menerima isi yang sama dari keduanya.
/// </summary>
public static class InputErrorDescriber
{
    /// <summary><c>null</c> = bukan error input (kesalahan server, boleh dicoba lagi).</summary>
    public static InspectionJobErrorDto? Describe(Exception exception) => exception switch
    {
        RequestValidationException validation => new InspectionJobErrorDto
        {
            Status = 400,
            Title = "Request tidak valid",
            Errors = validation.Errors,
        },
        InvalidImageException invalidImage => new InspectionJobErrorDto
        {
            Status = 400,
            Title = "Gambar tidak bisa dibaca",
            Errors = new Dictionary<string, string[]> { ["image"] = [invalidImage.Message] },
        },
        PhotoNotInspectableException photo => new InspectionJobErrorDto
        {
            Status = 422,
            Code = PhotoNotInspectableException.Code,
            Reason = photo.Reason,
            Title = "Foto tidak layak dinilai",
            Detail = photo.Message,
        },
        _ => null,
    };
}
