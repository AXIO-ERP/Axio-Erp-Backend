namespace Nexora.Application.Common.Interfaces;

/// <summary>Who is calling. Implemented by the Api from the validated JWT (the Worker supplies its own).</summary>
public interface ICurrentUserService
{
    Guid? UserId { get; }
    bool IsAuthenticated { get; }
    Guid? EmployeeId { get; }
}

/// <summary>Request metadata that audit rows and refresh tokens record.</summary>
public interface IRequestContext
{
    string? IpAddress { get; }
    string? UserAgent { get; }
    Guid? CorrelationId { get; }
}

/// <summary>Cache-aside primitives. Redis is never the source of truth: every method must degrade to "miss" when Redis is down.</summary>
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken ct);
    Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct);
    Task RemoveAsync(string key, CancellationToken ct);
}