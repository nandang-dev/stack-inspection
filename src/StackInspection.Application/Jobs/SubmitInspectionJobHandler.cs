using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.CollectSku;
using StackInspection.Application.Configuration;
using StackInspection.Application.Contracts;
using StackInspection.Application.Exceptions;
using StackInspection.Application.Imaging;

namespace StackInspection.Application.Jobs;

/// <summary>
/// Menerima foto ke antrean: validasi ringan (tanpa decode) → simpan foto → catat job. Resolusi dan kelayakan foto
/// diperiksa worker supaya upload tetap cepat.
/// </summary>
public sealed class SubmitInspectionJobHandler
{
    private readonly IInspectionJobRepository _jobs;
    private readonly IJobPhotoStore _photos;
    private readonly IModelCatalog _models;
    private readonly QueueOptions _queue;
    private readonly UploadOptions _upload;

    public SubmitInspectionJobHandler(
        IInspectionJobRepository jobs,
        IJobPhotoStore photos,
        IModelCatalog models,
        IOptions<QueueOptions> queue,
        IOptions<UploadOptions> upload)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(upload);
        _jobs = jobs;
        _photos = photos;
        _models = models;
        _queue = queue.Value;
        _upload = upload.Value;
    }

    public async Task<InspectionJobResponse> HandleAsync(CollectSkuCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        QueueGuard.EnsureEnabled(_queue);
        UploadValidator.Validate(command.Image, _upload);
        _ = _models.Resolve(command.Model); // model tidak dikenal → 400 sekarang, bukan job gagal nanti
        if (_queue.MinFreeDiskMb > 0 && _photos.GetFreeDiskMb() < _queue.MinFreeDiskMb)
        {
            throw new QueueUnavailableException(QueueErrorCodes.Full, "Penyimpanan server hampir penuh. Coba lagi nanti.");
        }

        double averageSeconds = await QueueGuard.AverageSecondsAsync(_jobs, _queue, cancellationToken).ConfigureAwait(false);
        Guid id = Guid.NewGuid();
        string imagePath = await _photos.SaveAsync(id, command.Image, cancellationToken).ConfigureAwait(false);
        InspectionJobSnapshot? added = null;
        try
        {
            InspectionJob job = new()
            {
                Id = id,
                Model = string.IsNullOrWhiteSpace(command.Model) ? null : command.Model.Trim(),
                CandidateSkus = CollectSkuHandler.NormalizeCandidates(command.CandidateSkus),
                ImagePath = imagePath,
            };
            // tanpa token klien: koneksi yang putus di tengah INSERT tidak boleh meninggalkan job tanpa foto
            added = await _jobs.TryAddAsync(job, _queue.MaxQueuedJobs, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (added is null)
            {
                _photos.Delete(imagePath);
            }
        }

        return added is null
            ? throw new QueueUnavailableException(QueueErrorCodes.Full, $"Antrean penuh ({_queue.MaxQueuedJobs} foto). Coba lagi nanti.")
            : InspectionJobMapper.ToResponse(added, averageSeconds);
    }
}

internal static class QueueGuard
{
    public static void EnsureEnabled(QueueOptions queue)
    {
        if (!queue.Enabled)
        {
            throw new QueueUnavailableException(QueueErrorCodes.Disabled, "Antrean inspeksi tidak diaktifkan di server ini.");
        }
    }

    public static async Task<double> AverageSecondsAsync(IInspectionJobRepository jobs, QueueOptions queue, CancellationToken cancellationToken) =>
        await jobs.GetAverageDurationMsAsync(cancellationToken).ConfigureAwait(false) / 1000 ?? queue.DefaultJobSeconds;
}
