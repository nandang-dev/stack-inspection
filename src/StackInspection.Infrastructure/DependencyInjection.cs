using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Configuration;
using StackInspection.Infrastructure.Fakes;
using StackInspection.Infrastructure.Jobs;
using StackInspection.Infrastructure.Logging;
using StackInspection.Infrastructure.Vision;

namespace StackInspection.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Vision asli (ONNX Runtime + OpenCV + PaddleOCR) atau fake dari fixture JSON, sesuai <c>Vision:UseFake</c>.
    /// Pilihan dibuat saat service pertama kali dipakai (konfigurasi final), sehingga model dan library
    /// native hanya dimuat jika memang dipakai.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // antrean: koneksi dibuat saat pertama kali dipakai, jadi database tidak dibutuhkan jika Queue:Enabled = false
        services.AddSingleton(sp => NpgsqlDataSource.Create(
            sp.GetRequiredService<IConfiguration>().GetConnectionString(QueueOptions.ConnectionStringName)
            ?? throw new InvalidOperationException($"ConnectionStrings:{QueueOptions.ConnectionStringName} belum diisi.")));
        services.AddSingleton(sp => new Lazy<NpgsqlDataSource>(sp.GetRequiredService<NpgsqlDataSource>));
        services.AddSingleton<IInspectionJobRepository, PostgresInspectionJobRepository>();
        services.AddSingleton<IJobPhotoStore, FileSystemJobPhotoStore>();

        // log per request ikut dikirim di response Collect SKU dan preview (lihat ProcessingLogCollector)
        services.AddSingleton<ProcessingLogCollector>();
        services.AddSingleton<IProcessingLog>(sp => sp.GetRequiredService<ProcessingLogCollector>());
        services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<ProcessingLogCollector>());

        services.AddSingleton<FakeVisionFixtureProvider>();
        services.AddSingleton<FakeImageDecoder>();
        services.AddSingleton<FakeCartonDetector>();
        services.AddSingleton<FakeSkuLabelReader>();
        services.AddSingleton<FakeTextSpotter>();
        services.AddSingleton<FakeModelCatalog>();
        services.AddSingleton<FakePhotoClassifier>();
        services.AddSingleton<FakeCartonEmbedder>();
        services.AddSingleton<FakeLabelLocator>();
        services.AddSingleton<FakeTextLineRecognizer>();
        services.AddSingleton<FakeSackDetector>();
        services.AddSingleton<FakePreviewPhotoEncoder>();

        services.AddSingleton<OpenCvImageDecoder>();
        services.AddSingleton<OnnxCartonDetector>();
        services.AddSingleton<PaddleOcrTextReader>();
        services.AddSingleton<FileSystemModelCatalog>();
        services.AddSingleton<OnnxPhotoClassifier>();
        services.AddSingleton<OnnxCartonEmbedder>();
        services.AddSingleton<OnnxLabelLocator>();
        services.AddSingleton<OnnxTextLineRecognizer>();
        services.AddSingleton<OnnxSackDetector>();
        services.AddSingleton<OpenCvPreviewPhotoEncoder>();

        services.AddSingleton<IModelCatalog>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeModelCatalog>()
            : sp.GetRequiredService<FileSystemModelCatalog>());

        services.AddSingleton<IPreviewPhotoEncoder>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakePreviewPhotoEncoder>()
            : sp.GetRequiredService<OpenCvPreviewPhotoEncoder>());
        services.AddSingleton<IImageDecoder>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeImageDecoder>()
            : sp.GetRequiredService<OpenCvImageDecoder>());
        services.AddSingleton<ICartonDetector>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeCartonDetector>()
            : sp.GetRequiredService<OnnxCartonDetector>());
        services.AddSingleton<ISkuLabelReader>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeSkuLabelReader>()
            : sp.GetRequiredService<PaddleOcrTextReader>());
        services.AddSingleton<ITextSpotter>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeTextSpotter>()
            : sp.GetRequiredService<PaddleOcrTextReader>());
        services.AddSingleton<IPhotoClassifier>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakePhotoClassifier>()
            : sp.GetRequiredService<OnnxPhotoClassifier>());
        services.AddSingleton<ICartonEmbedder>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeCartonEmbedder>()
            : sp.GetRequiredService<OnnxCartonEmbedder>());
        services.AddSingleton<ILabelLocator>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeLabelLocator>()
            : sp.GetRequiredService<OnnxLabelLocator>());
        services.AddSingleton<ITextLineRecognizer>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeTextLineRecognizer>()
            : sp.GetRequiredService<OnnxTextLineRecognizer>());
        services.AddSingleton<ISackDetector>(sp => UseFake(sp)
            ? sp.GetRequiredService<FakeSackDetector>()
            : sp.GetRequiredService<OnnxSackDetector>());
        return services;
    }

    private static bool UseFake(IServiceProvider services) =>
        services.GetRequiredService<IOptions<VisionOptions>>().Value.UseFake;
}
