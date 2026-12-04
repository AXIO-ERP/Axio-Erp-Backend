using System.Diagnostics;

using FluentValidation;

using Microsoft.AspNetCore.Diagnostics;

using Nexora.Api.Common;
using Nexora.Application.Common.Exceptions;
using Nexora.Domain.Common;

namespace Nexora.Api.Middleware;

public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        // Client went away: nothing to write back.
        if (exception is OperationCanceledException && http.RequestAborted.IsCancellationRequested)
        {
            http.Response.StatusCode = 499;
            return true;
        }

        var (status, error) = Map(exception, http);

        if (status >= 500)
            logger.LogError(exception, "Unhandled exception. TraceId {TraceId}", error.TraceId);   // full detail stays in logs
        else
            logger.LogInformation("Handled {ExceptionType} ({Code}): {Message}", exception.GetType().Name, error.Code, error.Message);

        http.Response.StatusCode = status;
        await http.Response.WriteAsJsonAsync(ApiResponse.Fail(error), ct);
        return true;
    }

    private static (int Status, ApiError Error) Map(Exception ex, HttpContext http)
    {
        var traceId = Activity.Current?.Id ?? http.TraceIdentifier;

        return ex switch
        {
            ValidationException v => (400, new ApiError("VALIDATION_ERROR", "One or more validation errors occurred.",
                v.Errors.Select(e => new ApiErrorDetail(FieldNames.ToCamelPath(e.PropertyName), e.ErrorMessage)).ToList(), traceId)),
            BadHttpRequestException b => (b.StatusCode, new ApiError("BAD_REQUEST", "The request could not be processed.", null, traceId)),
            NotFoundException n => (404, new ApiError("NOT_FOUND", n.Message, null, traceId)),
            UnauthorizedException u => (401, new ApiError(u.Code, u.Message, null, traceId)),
            ForbiddenException f => (403, new ApiError("FORBIDDEN", f.Message, null, traceId)),
            ConflictException c => (409, new ApiError(c.Code, c.Message,
                c.Details?.Select(d => new ApiErrorDetail(FieldNames.ToCamelPath(d.Field), d.Message)).ToList(), traceId)),   // includes ConcurrencyConflictException
            DomainException d => (422, new ApiError(d.Code, d.Message, null, traceId)),
            _ => (500, new ApiError("INTERNAL_ERROR", "An unexpected error occurred.", null, traceId))
        };
    }
}