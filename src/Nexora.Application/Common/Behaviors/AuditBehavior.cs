using System.Reflection;

using MediatR;

using Nexora.Application.Common.Auditing;

namespace Nexora.Application.Common.Behaviors;

/// <summary>
/// Design 24.2: wraps COMMANDS marked [Auditable]. It only opens the audit scope; the rows themselves are written by
/// the persistence layer inside SaveChanges (same transaction), because only there are old and new values both known.
/// </summary>
public sealed class AuditBehavior<TRequest, TResponse>(IAuditScope scope)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    // Reflection runs once per closed generic type, not once per request.
    private static readonly string? Action = typeof(TRequest).GetCustomAttribute<AuditableAttribute>()?.Action;

    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (Action is not null) scope.Begin(Action);
        return next();
    }
}