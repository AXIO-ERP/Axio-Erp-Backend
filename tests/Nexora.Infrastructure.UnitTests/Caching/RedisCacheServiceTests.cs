using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Nexora.Infrastructure.Caching;

using StackExchange.Redis;

namespace Nexora.Infrastructure.UnitTests.Caching;

/// <summary>
/// The contract that matters: with Redis unreachable the cache behaves like an empty cache. It never throws.
/// Nothing listens on port 1, so every call fails fast (design 16.2 / 31: Redis is an optimisation, not a dependency).
/// </summary>
public class RedisCacheServiceTests : IAsyncLifetime
{
    private IConnectionMultiplexer _redis = null!;
    private RedisCacheService _cache = null!;

    public async Task InitializeAsync()
    {
        _redis = await ConnectionMultiplexer.ConnectAsync(
            "localhost:1,abortConnect=false,connectTimeout=200,syncTimeout=200,asyncTimeout=200");
        _cache = new RedisCacheService(_redis, NullLogger<RedisCacheService>.Instance);
    }

    public async Task DisposeAsync() => await _redis.DisposeAsync();

    [Fact]
    public async Task Get_returns_a_miss_when_redis_is_down()
    {
        var value = await _cache.GetAsync<string>("user:1:permissions", CancellationToken.None);

        value.Should().BeNull();
    }

    [Fact]
    public async Task Set_does_not_throw_when_redis_is_down()
    {
        var act = () => _cache.SetAsync("user:1:permissions", new[] { "inventory.product.read" }, TimeSpan.FromMinutes(15), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Remove_does_not_throw_when_redis_is_down()
    {
        var act = () => _cache.RemoveAsync("user:1:permissions", CancellationToken.None);

        await act.Should().NotThrowAsync();
    }
}