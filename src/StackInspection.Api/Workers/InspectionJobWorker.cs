using Microsoft.Extensions.Options;
using StackInspection.Application.Configuration;
using StackInspection.Application.Jobs;

namespace StackInspection.Api.Workers;

/// <summary>Memproses antrean satu job pada satu waktu selama aplikasi hidup. Tidak berjalan jika <c>Queue:Enabled</c> = false.</summary>
internal sealed partial class InspectionJobWorker(
    IServiceScopeFactory scopes, IOptions<QueueOptions> queue, ILogger<InspectionJobWorker> logger) : BackgroundService
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ErrorDelay = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!queue.Value.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        LogStarted(logger, queue.Value.MaxQueuedJobs, queue.Value.ResultRetentionDays);
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay = TimeSpan.Zero;
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                bool processed = await scope.ServiceProvider.GetRequiredService<ProcessInspectionJobHandler>()
                    .ProcessNextAsync(stoppingToken).ConfigureAwait(false);
                delay = processed ? TimeSpan.Zero : IdleDelay;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // mis. database mati: worker harus tetap hidup dan mencoba lagi
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogError(logger, exception, ErrorDelay.TotalSeconds);
                delay = ErrorDelay;
            }

            await Task.Delay(delay, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Antrean inspeksi nonaktif (Queue:Enabled = false)")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Antrean inspeksi aktif: maks {MaxQueuedJobs} job, hasil disimpan {RetentionDays} hari")]
    private static partial void LogStarted(ILogger logger, int maxQueuedJobs, int retentionDays);

    [LoggerMessage(Level = LogLevel.Error, Message = "Antrean inspeksi: gagal mengambil/menyimpan job, dicoba lagi dalam {Seconds} detik")]
    private static partial void LogError(ILogger logger, Exception exception, double seconds);
}
