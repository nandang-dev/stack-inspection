using StackInspection.Application.Configuration;
using StackInspection.Application.Exceptions;

namespace StackInspection.Application.Imaging;

/// <summary>Validasi foto tanpa decode (ukuran dan format), dipakai Collect SKU dan penerimaan job.</summary>
internal static class UploadValidator
{
    public static void Validate(ReadOnlyMemory<byte> image, UploadOptions options)
    {
        if (image.IsEmpty)
        {
            throw new RequestValidationException("image", "File gambar kosong.");
        }

        if (image.Length > options.MaxFileSizeBytes)
        {
            throw new RequestValidationException("image", $"Ukuran file melebihi batas {options.MaxFileSizeMb} MB.");
        }

        if (ImageFormatDetector.Detect(image.Span) == ImageFormat.Unsupported)
        {
            throw new RequestValidationException("image", "Format gambar tidak didukung. Gunakan JPG atau PNG.");
        }
    }
}
