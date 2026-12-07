using System.ComponentModel.DataAnnotations;

namespace StackInspection.Api.Contracts;

/// <summary>
/// Form endpoint Preview dari hasil + foto (<c>multipart/form-data</c>): hasil Collect SKU dalam bentuk JSON string
/// beserta foto aslinya, agar panel posisi di foto menampilkan foto di bawah kotak.
/// </summary>
public sealed class StackPreviewFromResultWithPhotoRequest
{
    /// <summary>Response Collect SKU (atau output LLM berskema sama) apa adanya, sebagai JSON string. Wajib.</summary>
    public string? CollectResult { get; init; }

    /// <summary>
    /// Foto asli JPG/PNG, maksimal <c>Upload:MaxFileSizeMb</c>. Wajib. Ukurannya setelah orientasi EXIF harus sama
    /// dengan <c>imageWidth</c> x <c>imageHeight</c> di <c>collectResult</c>.
    /// </summary>
    public IFormFile? Image { get; init; }

    /// <summary>Master SKU dalam bentuk JSON array (opsional), sama seperti Preview.</summary>
    public string? MasterSkus { get; init; }

    /// <summary>Token input LLM (opsional, ≥ 0), sama seperti Preview dari hasil.</summary>
    [Range(0, long.MaxValue)]
    public long? InputTokens { get; init; }

    /// <summary>Token output LLM (opsional, ≥ 0), sama seperti Preview dari hasil.</summary>
    [Range(0, long.MaxValue)]
    public long? OutputTokens { get; init; }

    /// <summary>Token yang ditampilkan di halaman; null jika keduanya tidak diisi.</summary>
    public TokenUsageDto? ToTokenUsage() => InputTokens is null && OutputTokens is null
        ? null
        : new TokenUsageDto { InputTokens = InputTokens ?? 0, OutputTokens = OutputTokens ?? 0 };
}
