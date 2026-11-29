namespace Nexora.Application.Common.Exceptions;

/// <summary>404: the requested resource does not exist.</summary>
public sealed class NotFoundException(string entity, object key)
    : Exception($"{entity} '{key}' was not found.");

/// <summary>403: authenticated, but not allowed.</summary>
public sealed class ForbiddenException(string message) : Exception(message);

/// <summary>One field-level reason inside a 409 (Week 3). Same shape a 400 uses in error.details.</summary>
public sealed record ErrorDetail(string Field, string Message);

/// <summary>409: the request conflicts with current state (duplicate, stale data, not enough stock).</summary>
public class ConflictException : Exception
{
    public ConflictException(string code, string message, Exception? inner = null, IReadOnlyList<ErrorDetail>? details = null)
        : base(message, inner)
    {
        Code = code;
        Details = details;
    }

    public string Code { get; }

    /// <summary>Optional: which fields of the request caused the conflict (Week 3: the stock line that was short).</summary>
    public IReadOnlyList<ErrorDetail>? Details { get; }
}

/// <summary>409: optimistic concurrency failure (someone else changed the row).</summary>
public sealed class ConcurrencyConflictException(Exception inner)
    : ConflictException("CONCURRENCY_CONFLICT", "The record was modified by someone else. Reload and retry.", inner);

/// <summary>401: no valid credentials were presented (bad login, unknown/expired/replayed refresh token).</summary>
public sealed class UnauthorizedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
