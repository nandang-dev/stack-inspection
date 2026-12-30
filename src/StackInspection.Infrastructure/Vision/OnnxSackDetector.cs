using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Configuration;
using StackInspection.Domain;

namespace StackInspection.Infrastructure.Vision;

/// <summary>
/// Detektor blok karung. Model: <c>&lt;Vision:ModelsDirectory&gt;/&lt;Vision:SackModel&gt;/*.onnx</c> (YOLOX 1 kelas dari
/// Carton Trainer, format output sama dengan model kardus), jadi preprocess, decode, dan NMS memakai
/// <see cref="OnnxCartonDetector"/>. Input size dari <c>model-card.json</c>; ambang dari <c>Vision:SackConfidence</c> /
/// <c>Vision:SackIouThreshold</c>, bukan dari model card. Folder dibaca saat pertama kali dipakai.
/// </summary>
public sealed class OnnxSackDetector : ISackDetector
{
    private readonly OnnxCartonDetector _detector;
    private readonly Lazy<DetectionModel?> _model;

    public OnnxSackDetector(OnnxCartonDetector detector, IOptions<VisionOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        VisionOptions vision = options.Value;
        _detector = detector;
        _model = new Lazy<DetectionModel?>(() => Load(vision));
    }

    public Task<IReadOnlyList<CartonBox>> DetectAsync(VisionImage image, CancellationToken cancellationToken) =>
        _model.Value is DetectionModel model
            ? _detector.DetectAsync(image, model, cancellationToken)
            : Task.FromResult<IReadOnlyList<CartonBox>>([]);

    private static DetectionModel? Load(VisionOptions vision)
    {
        if (string.IsNullOrWhiteSpace(vision.SackModel))
        {
            return null;
        }

        string folder = Path.Combine(OnnxCartonDetector.ResolvePath(vision.ModelsDirectory), vision.SackModel);
        DetectionModel model = FileSystemModelCatalog.ReadModel(folder, vision)
            ?? throw new FileNotFoundException(
                $"Model karung '{vision.SackModel}' tidak ditemukan: folder {folder} tidak berisi file .onnx (Vision:SackModel).",
                folder);
        return model with { ConfidenceThreshold = vision.SackConfidence, IouThreshold = vision.SackIouThreshold };
    }
}
