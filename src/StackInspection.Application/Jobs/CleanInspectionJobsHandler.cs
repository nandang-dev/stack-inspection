using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Configuration;

namespace StackInspection.Application.Jobs;

/// <summary>Perawatan berkala: pulihkan job macet, hapus job lama, hapus foto yatim.</summary>
public sealed partial class CleanInspectionJobsHandler
{
    /// <summary>Foto tanpa job baru dianggap yatim setelah umur ini (upload yang sedang berjalan belum punya job).</summary>
    private static readonly TimeSpan OrphanAge = TimeSpan.FromHours(1);

    private readonly IInspectionJobRepository _jobs;
    private readonly IJobPhotoStore _photos;
    private readonly QueueOptions _queue;
    private readonly ILogger<CleanInspectionJobsHandler> _logger;

    public CleanInspectionJobsHandler(
        IInspectionJobRepository jobs, IJobPhotoStore photos, IOptions<QueueOptions> queue, ILogger<CleanInspectionJobsHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(queue);
        _jobs = jobs;
        _photos = photos;
        _queue = queue.Value;
        _logger = logger;
    }

    public async Task HandleAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<RecoveredInspectionJob> recovered = await _jobs.RecoverStuckAsync(
            TimeSpan.FromMinutes(_queue.StuckAfterMinutes),
            _queue.MaxAttempts,
            InspectionJobMapper.Serialize(ProcessInspectionJobHandler.AttemptsExhausted()),
            cancellationToken).ConfigureAwait(false);
        foreach (RecoveredInspectionJob job in recovered)
        {
            LogRecovered(_logger, job.Id, job.Failed ? InspectionJobStatus.Failed : InspectionJobStatus.Queued);
        }

        int deletedJobs = await _jobs
            .DeleteFinishedAsync(TimeSpan.FromDays(_queue.ResultRetentionDays), cancellationToken)
            .ConfigureAwait(false);
        int deletedPhotos = _photos.DeleteOrphans(
            await _jobs.GetActiveImagePathsAsync(cancellationToken).ConfigureAwait(false), OrphanAge);
        if (deletedJobs + deletedPhotos > 0)
        {
            LogCleaned(_logger, deletedJobs, deletedPhotos);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId}: macet, dipulihkan menjadi {Status}")]
    private static partial void LogRecovered(ILogger logger, Guid jobId, string status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Antrean dibersihkan: {Jobs} job lama, {Photos} foto yatim")]
    private static partial void LogCleaned(ILogger logger, int jobs, int photos);
}
