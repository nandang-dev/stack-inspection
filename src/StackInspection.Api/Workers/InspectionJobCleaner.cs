using Microsoft.Extensions.Options;
using StackInspection.Application.Configuration;
using StackInspection.Application.Jobs;

namespace StackInspection.Api.Workers;

/// <summary>Menjalankan perawatan antrean saat start dan setiap menit. Tidak berjalan jika <c>Queue:Enabled</c> = false.</summary>
internal sealed partial class InspectionJobCleaner(
    IServiceScopeFactory scopes, IOptions<QueueOptions> queue, ILogger<InspectionJobCleaner> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!queue.Value.Enabled)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CleanInspectionJobsHandler>()
                    .HandleAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // perawatan yang gagal dicoba lagi di putaran berikutnya
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogError(logger, exception);
            }

            await Task.Delay(Interval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Antrean inspeksi: perawatan berkala gagal")]
    private static partial void LogError(ILogger logger, Exception exception);
}
