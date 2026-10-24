namespace Nexora.Application.Common.Exceptions;

/// <summary>404: the requested resource does not exist.</summary>
public sealed class NotFoundException(string entity, object key)
    : Exception($"{entity} '{key}' was not found.");

/// <summary>403: authenticated, but not allowed.</summary>
public sealed class ForbiddenException(string message) : Exception(message);

/// <summary>409: the request conflicts with current state (duplicate, stale data).</summary>
public class ConflictException : Exception
{
    public ConflictException(string code, string message, Exception? inner = null) : base(message, inner) => Code = code;
    public string Code { get; }
}

/// <summary>409: optimistic concurrency failure (someone else changed the row).</summary>
public sealed class ConcurrencyConflictException(Exception inner)
    : ConflictException("CONCURRENCY_CONFLICT", "The record was modified by someone else. Reload and retry.", inner);

/// <summary>401: no valid credentials were presented (bad login, unknown/expired/replayed refresh token).</summary>
public sealed class UnauthorizedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}