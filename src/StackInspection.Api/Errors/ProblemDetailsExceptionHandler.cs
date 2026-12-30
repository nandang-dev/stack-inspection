using System.Data.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using StackInspection.Application.Contracts;
using StackInspection.Application.Exceptions;

namespace StackInspection.Api.Errors;

/// <summary>Memetakan exception aplikasi ke <see cref="ProblemDetails"/> (400 / 404 / 422 / 503 / 500).</summary>
internal sealed partial class ProblemDetailsExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<ProblemDetailsExceptionHandler> logger) : IExceptionHandler
{
    public const string PhotoProblemType = "https://planogram.local/problems/photo-not-inspectable";

    private const string QueueRetryAfterSeconds = "60";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ProblemDetails problem;
        switch (exception)
        {
            case Exception when InputErrorDescriber.Describe(exception) is InspectionJobErrorDto input:
                problem = FromInputError(input);
                break;
            case InspectionJobNotFoundException notFound:
                problem = Coded(StatusCodes.Status404NotFound, "Job tidak ditemukan", notFound.Message, QueueErrorCodes.JobNotFound);
                break;
            case QueueUnavailableException queue:
                problem = QueueUnavailable(httpContext, queue.Message, queue.Code);
                break;
            case OperationCanceledException when httpContext.RequestAborted.IsCancellationRequested:
                return true; // client memutus koneksi
            case DbException:
                LogUnhandled(logger, exception);
                problem = QueueUnavailable(httpContext, "Database antrean tidak bisa dihubungi. Coba lagi nanti.", QueueErrorCodes.Unavailable);
                break;
            default:
                LogUnhandled(logger, exception);
                problem = new ProblemDetails
                {
                    Status = StatusCodes.Status500InternalServerError,
                    Title = "Terjadi kesalahan pada server",
                };
                break;
        }

        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        }).ConfigureAwait(false);
    }

    private static ProblemDetails FromInputError(InspectionJobErrorDto error)
    {
        if (error.Errors is not null)
        {
            return new ValidationProblemDetails(error.Errors.ToDictionary(e => e.Key, e => e.Value))
            {
                Status = error.Status,
                Title = error.Title,
            };
        }

        ProblemDetails problem = new() { Type = PhotoProblemType, Status = error.Status, Title = error.Title, Detail = error.Detail };
        problem.Extensions["code"] = error.Code;
        problem.Extensions["reason"] = error.Reason;
        return problem;
    }

    private static ProblemDetails QueueUnavailable(HttpContext httpContext, string detail, string code)
    {
        if (code != QueueErrorCodes.Disabled)
        {
            httpContext.Response.Headers.RetryAfter = QueueRetryAfterSeconds;
        }

        return Coded(StatusCodes.Status503ServiceUnavailable, "Antrean tidak tersedia", detail, code);
    }

    private static ProblemDetails Coded(int status, string title, string detail, string code)
    {
        ProblemDetails problem = new() { Status = status, Title = title, Detail = detail };
        problem.Extensions["code"] = code;
        return problem;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Error tak tertangani")]
    private static partial void LogUnhandled(ILogger logger, Exception exception);
}
