using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StackInspection.Application.Abstractions;

namespace StackInspection.Api.Errors;

/// <summary>
/// Pembatas jumlah proses vision yang berjalan bersamaan, berbagi <see cref="IInspectionGate"/> dengan worker antrean.
/// Request di luar batas langsung ditolak 429 <c>SERVER_BUSY</c>: request yang diantrekan tetap memakan RAM,
/// dan client/proxy biasanya sudah timeout sebelum gilirannya tiba.
/// </summary>
internal static class InspectionConcurrency
{
    public const string PolicyName = "inspection";

    public const string BusyCode = "SERVER_BUSY";

    public const string BusyProblemType = "https://planogram.local/problems/server-busy";

    private const int RetryAfterSeconds = 30;

    public static IServiceCollection AddInspectionConcurrency(this IServiceCollection services)
    {
        return services.AddRateLimiter(options =>
        {
            options.AddPolicy<string, GatePolicy>(PolicyName);
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                HttpContext http = context.HttpContext;
                http.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                ProblemDetails problem = new()
                {
                    Type = BusyProblemType,
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "Server sedang memproses foto lain",
                    Detail = $"Coba lagi dalam {RetryAfterSeconds} detik.",
                };
                problem.Extensions["code"] = BusyCode;
                await http.RequestServices.GetRequiredService<IProblemDetailsService>()
                    .WriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem })
                    .ConfigureAwait(false);
            };
        });
    }

    /// <summary>Satu partisi untuk semua klien: batasnya milik server, bukan per klien.</summary>
    private sealed class GatePolicy(IInspectionGate gate) : IRateLimiterPolicy<string>
    {
        public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => null; // pakai RateLimiterOptions.OnRejected

        public RateLimitPartition<string> GetPartition(HttpContext httpContext) =>
            RateLimitPartition.Get(PolicyName, _ => new GateLimiter(gate));
    }

    /// <summary>Menerjemahkan <see cref="IInspectionGate"/> ke rate limiter ASP.NET Core; tidak pernah menunggu.</summary>
    private sealed class GateLimiter(IInspectionGate gate) : RateLimiter
    {
        public override TimeSpan? IdleDuration => null; // null = tidak dibuang saat menganggur

        public override RateLimiterStatistics? GetStatistics() => null;

        protected override RateLimitLease AttemptAcquireCore(int permitCount) => new GateLease(gate.TryEnter());

        protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AttemptAcquireCore(permitCount));
    }

    private sealed class GateLease(IDisposable? slot) : RateLimitLease
    {
        public override bool IsAcquired => slot is not null;

        public override IEnumerable<string> MetadataNames => [];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = null;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                slot?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
