using Microsoft.Extensions.Options;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Configuration;

namespace StackInspection.Application.Jobs;

/// <inheritdoc cref="IInspectionGate"/>
public sealed class InspectionGate : IInspectionGate, IDisposable
{
    private readonly SemaphoreSlim _slots;

    public InspectionGate(IOptions<VisionOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _slots = new SemaphoreSlim(options.Value.MaxConcurrentInspections);
    }

    public IDisposable? TryEnter() => _slots.Wait(0) ? new Slot(_slots) : null;

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Slot(_slots);
    }

    public void Dispose() => _slots.Dispose();

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}
