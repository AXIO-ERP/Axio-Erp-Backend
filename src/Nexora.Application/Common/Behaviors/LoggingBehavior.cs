using System.Diagnostics;

using MediatR;

using Microsoft.Extensions.Logging;

namespace Nexora.Application.Common.Behaviors;

public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            return await next();
        }
        finally
        {
            logger.LogInformation("Handled {RequestName} in {ElapsedMs:0.0} ms",
                typeof(TRequest).Name, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}