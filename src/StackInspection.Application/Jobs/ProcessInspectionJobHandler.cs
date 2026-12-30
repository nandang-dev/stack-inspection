using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.CollectSku;
using StackInspection.Application.Configuration;
using StackInspection.Application.Contracts;
using StackInspection.Application.Exceptions;

namespace StackInspection.Application.Jobs;

/// <summary>Memproses satu job tertua: baca foto → Collect SKU → simpan hasil/error → hapus foto.</summary>
public sealed partial class ProcessInspectionJobHandler
{
    private readonly IInspectionJobRepository _jobs;
    private readonly IJobPhotoStore _photos;
    private readonly IInspectionGate _gate;
    private readonly CollectSkuHandler _collect;
    private readonly QueueOptions _queue;
    private readonly ILogger<ProcessInspectionJobHandler> _logger;

    public ProcessInspectionJobHandler(
        IInspectionJobRepository jobs,
        IJobPhotoStore photos,
        IInspectionGate gate,
        CollectSkuHandler collect,
        IOptions<QueueOptions> queue,
        ILogger<ProcessInspectionJobHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(queue);
        _jobs = jobs;
        _photos = photos;
        _gate = gate;
        _collect = collect;
        _queue = queue.Value;
        _logger = logger;
    }

    /// <summary>false = antrean kosong. Error database diteruskan ke pemanggil; job-nya dipulihkan sebagai job macet.</summary>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        // dicek sebelum mengambil giliran supaya worker yang menganggur tidak membuat endpoint langsung menjawab 429
        if (!await _jobs.HasQueuedAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        using IDisposable slot = await _gate.EnterAsync(cancellationToken).ConfigureAwait(false);
        InspectionJob? job = await _jobs.ClaimNextAsync(cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return false;
        }

        Stopwatch stopwatch = Stopwatch.StartNew();
        CollectSkuResponse? response = null;
        InspectionJobErrorDto? failure = null;
        try
        {
            byte[]? photo = job.ImagePath is null ? null : await _photos.ReadAsync(job.ImagePath, cancellationToken).ConfigureAwait(false);
            if (photo is null)
            {
                failure = ServerError(QueueErrorCodes.PhotoMissing, "Foto tidak ditemukan di server. Kirim ulang foto.");
            }
            else
            {
                response = await _collect
                    .HandleAsync(new CollectSkuCommand(photo, job.CandidateSkus, job.Model), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // aplikasi berhenti (deploy): bukan salah fotonya, percobaan tidak dihitung
            await _jobs.RequeueAsync(job.Id, job.AttemptCount, countAttempt: false, CancellationToken.None).ConfigureAwait(false);
            LogReleased(_logger, job.Id);
            throw;
        }
        catch (Exception exception) when (InputErrorDescriber.Describe(exception) is InspectionJobErrorDto described)
        {
            failure = described;
        }
#pragma warning disable CA1031 // error apa pun saat memproses satu foto tidak boleh menghentikan antrean
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogAttemptFailed(_logger, exception, job.Id, job.AttemptCount, _queue.MaxAttempts);
            if (job.AttemptCount < _queue.MaxAttempts)
            {
                await _jobs.RequeueAsync(job.Id, job.AttemptCount, countAttempt: true, CancellationToken.None).ConfigureAwait(false);
                return true;
            }

            failure = AttemptsExhausted();
        }

        // tanpa token: hasil yang sudah selesai dihitung tetap disimpan walaupun aplikasi sedang berhenti
        int durationMs = (int)stopwatch.ElapsedMilliseconds;
        bool saved = response is not null
            ? await _jobs.CompleteAsync(job.Id, job.AttemptCount, InspectionJobMapper.Serialize(response), durationMs, CancellationToken.None).ConfigureAwait(false)
            : await _jobs.FailAsync(job.Id, job.AttemptCount, InspectionJobMapper.Serialize(failure), durationMs, CancellationToken.None).ConfigureAwait(false);
        if (!saved)
        {
            LogStale(_logger, job.Id, job.AttemptCount);
            return true; // foto masih dipakai percobaan yang baru
        }

        if (job.ImagePath is not null)
        {
            _photos.Delete(job.ImagePath);
        }

        LogFinished(_logger, job.Id, response is not null ? InspectionJobStatus.Succeeded : InspectionJobStatus.Failed, failure?.Code, durationMs);
        return true;
    }

    internal static InspectionJobErrorDto AttemptsExhausted() =>
        ServerError(QueueErrorCodes.ProcessingFailed, "Foto gagal diproses karena kesalahan server. Kirim ulang foto.");

    private static InspectionJobErrorDto ServerError(string code, string detail) =>
        new() { Status = 500, Code = code, Title = "Terjadi kesalahan pada server", Detail = detail };

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId}: {Status} {Code} ({DurationMs} ms)")]
    private static partial void LogFinished(ILogger logger, Guid jobId, string status, string? code, int durationMs);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobId}: percobaan {Attempt}/{MaxAttempts} gagal")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid jobId, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId}: hasil percobaan {Attempt} diabaikan karena job sudah diambil ulang")]
    private static partial void LogStale(ILogger logger, Guid jobId, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobId}: dikembalikan ke antrean karena aplikasi berhenti")]
    private static partial void LogReleased(ILogger logger, Guid jobId);
}
