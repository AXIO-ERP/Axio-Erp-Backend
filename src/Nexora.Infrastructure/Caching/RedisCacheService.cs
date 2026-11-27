using System.Text.Json;

using Microsoft.Extensions.Logging;

using Nexora.Application.Common.Interfaces;

using StackExchange.Redis;

namespace Nexora.Infrastructure.Caching;

/// <summary>
/// Cache-aside storage (design 16.2). The one rule that matters: Redis is an optimisation, never a dependency.
/// Every failure is logged and turned into a plain cache miss, so the API keeps working (slower) when Redis is down.
/// </summary>
public sealed class RedisCacheService(IConnectionMultiplexer redis, ILogger<RedisCacheService> logger) : ICacheService
{
    public async Task<T?> GetAsync<T>(string key, CancellationToken ct)
    {
        try
        {
            var value = await redis.GetDatabase().StringGetAsync(key);
            return value.IsNullOrEmpty ? default : JsonSerializer.Deserialize<T>((string)value!);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            logger.LogWarning(ex, "Cache read failed for {Key}; treating it as a miss", key);
            return default;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct)
    {
        try
        {
            await redis.GetDatabase().StringSetAsync(key, JsonSerializer.Serialize(value), ttl);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Cache write failed for {Key}; continuing without caching", key);
        }
    }

    public async Task RemoveAsync(string key, CancellationToken ct)
    {
        try
        {
            await redis.GetDatabase().KeyDeleteAsync(key);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            // The TTL (15 min) is the safety net: a stale entry cannot outlive it.
            logger.LogWarning(ex, "Cache invalidation failed for {Key}; the entry will expire on its own", key);
        }
    }
}