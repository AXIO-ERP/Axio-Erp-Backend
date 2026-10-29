using Nexora.Application.Common.Interfaces;
using Nexora.Application.Identity.Abstractions;

namespace Nexora.Infrastructure.Identity;

/// <summary>Used when Redis is not configured: every read is a miss, so everything still works, only slower.</summary>
internal sealed class NullCacheService : ICacheService
{
    public Task<T?> GetAsync<T>(string key, CancellationToken ct) => Task.FromResult<T?>(default);
    public Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct) => Task.CompletedTask;
    public Task RemoveAsync(string key, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Replaced by the HR module in Week 8 (it owns hr.Employees.UserId). Until then no user has an employee id.</summary>
internal sealed class NullEmployeeIdResolver : IEmployeeIdResolver
{
    public Task<Guid?> ResolveAsync(Guid userId, CancellationToken ct) => Task.FromResult<Guid?>(null);
}
