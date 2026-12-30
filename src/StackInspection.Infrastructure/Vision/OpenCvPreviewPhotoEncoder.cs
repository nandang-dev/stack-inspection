using Microsoft.Extensions.Options;
using OpenCvSharp;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Configuration;
using StackInspection.Application.Exceptions;

namespace StackInspection.Infrastructure.Vision;

/// <summary>
/// Foto Preview dengan OpenCV: decode (orientasi EXIF diterapkan, sama seperti deteksi), perkecil ke
/// <see cref="PreviewOptions.PhotoMaxSide"/> dengan INTER_AREA, lalu JPEG <see cref="PreviewOptions.PhotoJpegQuality"/>.
/// Byte mentah tidak dipakai: foto HP yang diputar lewat EXIF tidak akan pas dengan koordinat kotak.
/// </summary>
public sealed class OpenCvPreviewPhotoEncoder(IOptions<PreviewOptions> options) : IPreviewPhotoEncoder
{
    private readonly PreviewOptions _options = options?.Value ?? throw new ArgumentNullException(nameof(options));

    public PreviewPhoto Encode(ReadOnlyMemory<byte> data)
    {
        using Mat source = Cv2.ImDecode(data.Span, ImreadModes.Color);
        if (source.Empty())
        {
            throw new InvalidImageException("Gambar tidak bisa dibaca.");
        }

        double scale = Math.Min(1.0, (double)_options.PhotoMaxSide / Math.Max(source.Width, source.Height));
        using Mat resized = new();
        if (scale < 1.0)
        {
            Size size = new(Math.Max(1, (int)Math.Round(source.Width * scale)), Math.Max(1, (int)Math.Round(source.Height * scale)));
            Cv2.Resize(source, resized, size, 0, 0, InterpolationFlags.Area);
        }
        else
        {
            source.CopyTo(resized);
        }

        Cv2.ImEncode(".jpg", resized, out byte[] jpeg, new ImageEncodingParam(ImwriteFlags.JpegQuality, _options.PhotoJpegQuality));
        return new PreviewPhoto($"data:image/jpeg;base64,{Convert.ToBase64String(jpeg)}", source.Width, source.Height);
    }
}
