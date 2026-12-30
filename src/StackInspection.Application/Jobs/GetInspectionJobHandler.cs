using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Configuration;
using StackInspection.Application.Contracts;
using StackInspection.Application.Exceptions;

namespace StackInspection.Application.Jobs;

/// <summary>Status dan hasil job.</summary>
public sealed class GetInspectionJobHandler
{
    /// <summary>Jumlah id maksimal per request status banyak job.</summary>
    public const int MaxIds = 50;

    private readonly IInspectionJobRepository _jobs;
    private readonly QueueOptions _queue;

    public GetInspectionJobHandler(IInspectionJobRepository jobs, IOptions<QueueOptions> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        _jobs = jobs;
        _queue = queue.Value;
    }

    public async Task<InspectionJobResponse> HandleAsync(Guid jobId, CancellationToken cancellationToken)
    {
        QueueGuard.EnsureEnabled(_queue);
        InspectionJobSnapshot job = await _jobs.GetAsync(jobId, cancellationToken).ConfigureAwait(false)
            ?? throw new InspectionJobNotFoundException(jobId);
        return InspectionJobMapper.ToResponse(job, await AverageSecondsAsync([job], cancellationToken).ConfigureAwait(false));
    }

    /// <param name="ids">Id job dipisah koma; urutan response mengikuti urutan ini.</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    public async Task<IReadOnlyList<InspectionJobResponse>> HandleManyAsync(string? ids, CancellationToken cancellationToken)
    {
        QueueGuard.EnsureEnabled(_queue);
        Guid[] wanted = Parse(ids);
        IReadOnlyList<InspectionJobSnapshot> jobs = await _jobs.GetManyAsync(wanted, cancellationToken).ConfigureAwait(false);
        double averageSeconds = await AverageSecondsAsync(jobs, cancellationToken).ConfigureAwait(false);
        Dictionary<Guid, InspectionJobSnapshot> byId = jobs.ToDictionary(j => j.Job.Id);
        return [.. wanted.Where(byId.ContainsKey).Select(id => InspectionJobMapper.ToResponse(byId[id], averageSeconds))];
    }

    private static Guid[] Parse(string? ids)
    {
        List<Guid> result = [];
        foreach (string text in (ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Guid.TryParse(text, out Guid id))
            {
                throw new RequestValidationException("ids", $"'{text}' bukan jobId yang valid.");
            }

            result.Add(id);
        }

        Guid[] distinct = [.. result.Distinct()];
        return distinct.Length is 0 or > MaxIds
            ? throw new RequestValidationException("ids", $"Isi 1 sampai {MaxIds} jobId, dipisah koma.")
            : distinct;
    }

    /// <summary>Rata-rata hanya dibutuhkan untuk perkiraan tunggu job yang masih antre.</summary>
    private async Task<double> AverageSecondsAsync(IReadOnlyList<InspectionJobSnapshot> jobs, CancellationToken cancellationToken) =>
        jobs.Any(j => j.Job.Status == InspectionJobStatus.Queued)
            ? await QueueGuard.AverageSecondsAsync(_jobs, _queue, cancellationToken).ConfigureAwait(false)
            : _queue.DefaultJobSeconds;
}
