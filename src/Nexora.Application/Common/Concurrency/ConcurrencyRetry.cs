using System.Reflection;

using MediatR;

using Microsoft.Extensions.Logging;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Exceptions;

namespace Nexora.Application.Common.Concurrency;

/// <summary>
/// Marks a COMMAND that may lose a race on a row guarded by a RowVersion (design 7.4): two requests that load the same
/// stock row cannot both save it. The command is run again ONCE on a conflict, from a clean slate; if it loses again,
/// the caller gets a 409 and decides whether to retry.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RetryOnConcurrencyAttribute : Attribute { }

/// <summary>
/// A module unit of work that can forget everything it has loaded. After a failed SaveChanges the tracked entities still hold
/// the stale values, so a retry must start from nothing. Each module context implements this (the Week 5 and 7 contexts too).
/// </summary>
public interface IDiscardableUnitOfWork
{
    void DiscardChanges();
}

public sealed class ConcurrencyRetryBehavior<TRequest, TResponse>(
    IEnumerable<IDiscardableUnitOfWork> units, IAuditScope audit, ILogger<ConcurrencyRetryBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    /// <summary>Design 7.4: "retried once on conflict, then surfaced as 'stock changed, please retry'".</summary>
    public const int MaxRetries = 1;

    // Reflection runs once per closed generic type, not once per request.
    private static readonly bool Enabled = typeof(TRequest).GetCustomAttribute<RetryOnConcurrencyAttribute>() is not null;

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (!Enabled) return await next();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await next();
            }
            catch (ConflictException ex) when (IsRetryable(ex) && attempt < MaxRetries)
            {
                logger.LogInformation("Retrying {RequestName} after {Code} (attempt {Attempt})", typeof(TRequest).Name, ex.Code, attempt + 1);

                foreach (var unit in units) unit.DiscardChanges();      // forget the stale rows: the handler will load fresh ones
                audit.ClearExplicit();                                   // and forget the audit records the failed attempt queued
            }
        }
    }

    /// <summary>
    /// A lost RowVersion race, or a unique-key race: two requests both tried to create the same lazily-created row
    /// (for example the very first StockItem of a product in a warehouse). On the second look the row exists.
    /// </summary>
    private static bool IsRetryable(ConflictException ex) => ex.Code is "CONCURRENCY_CONFLICT" or "UNIQUE_VIOLATION";
}