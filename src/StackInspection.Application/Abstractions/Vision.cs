using StackInspection.Domain;

namespace StackInspection.Application.Abstractions;

/// <summary>
/// Gambar yang sudah di-decode (orientasi EXIF sudah diterapkan). Implementasi Infrastructure
/// menyimpan data piksel sesuai library vision yang dipakai.
/// </summary>
public abstract class VisionImage : IDisposable
{
    protected VisionImage(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }
}

/// <summary>Men-decode file gambar (JPG/PNG).</summary>
public interface IImageDecoder
{
    /// <exception cref="Exceptions.InvalidImageException">Gambar tidak bisa dibaca.</exception>
    VisionImage Decode(ReadOnlyMemory<byte> data);
}

/// <summary>Metrik evaluasi model di golden test set (dari model card Carton Trainer).</summary>
public sealed record ModelMetrics(double Precision, double Recall, double Map50, double Map50To95);

/// <summary>Satu model deteksi yang tersedia.</summary>
public sealed record DetectionModel(
    string Name,
    string OnnxPath,
    int InputSize,
    double ConfidenceThreshold,
    double IouThreshold,
    string? Status,
    string? BaseModel,
    string? DatasetVersion,
    DateTimeOffset? TrainedAt,
    ModelMetrics? Metrics);

/// <summary>Daftar model deteksi yang tersedia di server.</summary>
public interface IModelCatalog
{
    IReadOnlyList<DetectionModel> List();

    string DefaultModelName { get; }

    /// <summary>Model dengan nama tersebut, atau model default jika <paramref name="name"/> kosong.</summary>
    /// <exception cref="Exceptions.RequestValidationException">Nama model tidak dikenal.</exception>
    DetectionModel Resolve(string? name);
}

/// <summary>Mendeteksi kardus pada foto dengan model tertentu.</summary>
public interface ICartonDetector
{
    Task<IReadOnlyList<CartonBox>> DetectAsync(VisionImage image, DetectionModel model, CancellationToken cancellationToken);
}

/// <summary>
/// Mendeteksi blok karung (satu kotak = satu blok karung yang menyambung) dengan model <c>Vision:SackModel</c>.
/// Mengembalikan daftar kosong jika model tidak diatur.
/// </summary>
/// <summary>
/// Foto untuk halaman Preview: JPEG yang sudah diputar sesuai EXIF dan diperkecil, sebagai data URI.
/// <paramref name="Width"/>/<paramref name="Height"/> = ukuran foto asli setelah orientasi EXIF (sama dengan
/// <c>imageWidth</c>/<c>imageHeight</c> Collect SKU), bukan ukuran foto yang diperkecil.
/// </summary>
public sealed record PreviewPhoto(string DataUri, int Width, int Height);

/// <summary>Menyiapkan foto upload untuk disisipkan ke halaman Preview.</summary>
public interface IPreviewPhotoEncoder
{
    /// <exception cref="Exceptions.InvalidImageException">Gambar tidak bisa dibaca.</exception>
    PreviewPhoto Encode(ReadOnlyMemory<byte> data);
}

public interface ISackDetector
{
    Task<IReadOnlyList<CartonBox>> DetectAsync(VisionImage image, CancellationToken cancellationToken);
}

/// <summary>Satu potongan teks hasil OCR. <paramref name="Box"/> = posisi teks di foto (null jika tidak diketahui).</summary>
public sealed record OcrText(string Text, double Confidence, BoundingBox? Box = null);

/// <summary>
/// Membaca semua teks di dalam area-area kardus dari foto resolusi asli dalam satu kali proses.
/// Setiap hasil wajib membawa <see cref="OcrText.Box"/> supaya bisa dicocokkan ke kardusnya.
/// </summary>
public interface ISkuLabelReader
{
    /// <param name="image">Foto.</param>
    /// <param name="regions">Area yang dibaca (koordinat foto).</param>
    /// <param name="minAreaWidth">
    /// 0 = resolusi asli dengan ambang default detektor. &gt; 0 = area yang lebih sempit dari ini (px) diperbesar
    /// sampai selebar ini (maks Vision:OcrMaxUpscale kali) dengan ambang Vision:OcrBoxScoreThreshold.
    /// </param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    Task<IReadOnlyList<OcrText>> ReadAllAsync(
        VisionImage image, IReadOnlyList<BoundingBox> regions, int minAreaWidth, CancellationToken cancellationToken);

    /// <summary>
    /// Membaca area label yang tegak (teks diputar 90°): setiap area dipotong, diputar 90° searah dan berlawanan
    /// jarum jam, lalu keduanya di-OCR. Arah yang salah biasanya menghasilkan angka acak, jadi pemanggil wajib
    /// menyaring hasilnya. <see cref="OcrText.Box"/> = area asal (koordinat foto).
    /// </summary>
    /// <param name="image">Foto.</param>
    /// <param name="regions">Area label tegak (koordinat foto).</param>
    /// <param name="minAreaWidth">Sama seperti <see cref="ReadAllAsync"/>, diukur setelah diputar.</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    Task<IReadOnlyList<OcrText>> ReadRotatedAsync(
        VisionImage image, IReadOnlyList<BoundingBox> regions, int minAreaWidth, CancellationToken cancellationToken);
}

/// <summary>Mencari teks pada area foto (dipakai untuk mendeteksi stempel aplikasi kamera).</summary>
public interface ITextSpotter
{
    Task<IReadOnlyList<OcrText>> SpotAsync(VisionImage image, BoundingBox region, CancellationToken cancellationToken);
}

/// <summary>Classifier kelayakan foto (fast reject) hasil Carton Trainer: memberi peluang foto harus ditolak.</summary>
public interface IPhotoClassifier
{
    /// <summary>p(tolak) 0–1 untuk foto utuh.</summary>
    Task<double> RejectProbabilityAsync(VisionImage image, CancellationToken cancellationToken);
}

/// <summary>Vektor tampilan kardus (embedder Carton Trainer) untuk mengenali kardus yang sama tanpa membaca label.</summary>
public interface ICartonEmbedder
{
    /// <summary>Satu vektor (panjang 1) per kotak, urutan sama dengan <paramref name="boxes"/>.</summary>
    Task<IReadOnlyList<float[]>> EmbedAsync(VisionImage image, IReadOnlyList<BoundingBox> boxes, CancellationToken cancellationToken);
}

/// <summary>Satu kotak label nomor SKU hasil label locator. <paramref name="Box"/> = koordinat foto.</summary>
public sealed record LabelBox(BoundingBox Box, double Confidence);

/// <summary>Label locator (Carton Trainer): mencari kotak label nomor SKU di setiap kardus.</summary>
public interface ILabelLocator
{
    /// <summary>
    /// Kotak label per kardus, urutan sama dengan <paramref name="cartons"/>. Daftar kosong = tidak ada label
    /// ditemukan (atau model nonaktif/tidak ada).
    /// </summary>
    Task<IReadOnlyList<IReadOnlyList<LabelBox>>> LocateAsync(
        VisionImage image, IReadOnlyList<BoundingBox> cartons, CancellationToken cancellationToken);
}

/// <summary>Putaran potongan teks sebelum dikenali.</summary>
public enum TextLineRotation
{
    /// <summary>Apa adanya (teks mendatar).</summary>
    None,

    /// <summary>Diputar 90° searah jarum jam.</summary>
    Clockwise,

    /// <summary>Diputar 90° berlawanan jarum jam.</summary>
    CounterClockwise,
}

/// <summary>Satu potongan berisi satu baris teks (mis. kotak label hasil label locator), koordinat foto.</summary>
public sealed record TextLineRegion(BoundingBox Box, TextLineRotation Rotation);

/// <summary>
/// Pengenal teks satu baris tanpa deteksi teks (recognizer saja): potongan sudah ditemukan label locator, jadi tahap
/// deteksi teks yang berat dilewati.
/// </summary>
public interface ITextLineRecognizer
{
    /// <summary>
    /// Satu hasil per area, urutan sama dengan <paramref name="regions"/>. <see cref="OcrText.Box"/> = area asal;
    /// teks kosong dengan keyakinan 0 jika tidak terbaca atau model nonaktif.
    /// </summary>
    Task<IReadOnlyList<OcrText>> RecognizeAsync(
        VisionImage image, IReadOnlyList<TextLineRegion> regions, CancellationToken cancellationToken);
}

/// <summary>Satu baris log yang ditulis selama memproses satu request (lihat <see cref="IProcessingLog"/>).</summary>
public sealed record ProcessingLogEntry(long AtMs, string Level, string Source, string Message);

/// <summary>
/// Menangkap log yang ditulis selama satu proses (mis. satu Collect SKU) supaya bisa dikirim di response dan preview,
/// tanpa harus membuka log server. Log server tetap ditulis seperti biasa.
/// </summary>
public interface IProcessingLog
{
    /// <summary>Mulai menangkap log di alur async ini sampai hasilnya di-dispose.</summary>
    IProcessingLogCapture Begin();
}

/// <summary>Penangkapan log yang sedang berjalan.</summary>
public interface IProcessingLogCapture : IDisposable
{
    /// <summary>Log yang tertangkap sejauh ini, urut waktu.</summary>
    IReadOnlyList<ProcessingLogEntry> Entries { get; }
}

