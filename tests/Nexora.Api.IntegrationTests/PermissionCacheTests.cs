using System.Net;
using System.Net.Http.Json;

using FluentAssertions;

using Microsoft.AspNetCore.Hosting;

using Nexora.Domain.Identity;

using StackExchange.Redis;

namespace Nexora.Api.IntegrationTests;

/// <summary>Design 16.2: permissions are cached per user for 15 minutes, invalidated on change, and Redis is never a hard dependency.</summary>
[Collection("api")]
public sealed class PermissionCacheTests(NexoraApiFactory factory)
{
    private static string Key(Guid userId) => $"user:{userId}:permissions";

    [Fact]
    public async Task Permissions_are_cached_in_redis_for_at_most_15_minutes()
    {
        using var session = await factory.SignedInAsync(RoleNames.Warehouse);          // login resolves (and therefore caches) the permission set
        await using var redis = await ConnectionMultiplexer.ConnectAsync(factory.RedisConnectionString);
        var db = redis.GetDatabase();

        (await db.KeyExistsAsync(Key(session.UserId))).Should().BeTrue();

        var ttl = await db.KeyTimeToLiveAsync(Key(session.UserId));
        ttl.Should().NotBeNull();
        ttl!.Value.Should().BeGreaterThan(TimeSpan.FromMinutes(14)).And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task Assigning_a_new_role_invalidates_the_cached_permissions()
    {
        using var admin = await factory.LoginAdminAsync();
        using var session = await factory.SignedInAsync(RoleNames.Employee);
        await using var redis = await ConnectionMultiplexer.ConnectAsync(factory.RedisConnectionString);
        var db = redis.GetDatabase();
        (await db.KeyExistsAsync(Key(session.UserId))).Should().BeTrue();

        var warehouseRoleId = await factory.RoleIdAsync(admin.Client, RoleNames.Warehouse);
        (await admin.Client.PutAsJsonAsync($"/api/v1/users/{session.UserId}/roles", new { roleIds = new[] { warehouseRoleId } })).EnsureSuccessStatusCode();

        (await db.KeyExistsAsync(Key(session.UserId))).Should().BeFalse("the stale entry must be gone the moment the change commits");
        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.OK);   // recomputed from the database
    }

    [Fact]
    public async Task The_api_keeps_working_when_redis_is_unreachable()
    {
        var user = await factory.CreateUserAsync(RoleNames.Warehouse);

        // Same app and database, but Redis points at a port nobody listens on.
        await using var degraded = factory.WithWebHostBuilder(b =>
            b.UseSetting("ConnectionStrings:Redis", "localhost:1,abortConnect=false,connectTimeout=300,syncTimeout=300,asyncTimeout=300"));
        var client = degraded.CreateClient();

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password });
        login.StatusCode.Should().Be(HttpStatusCode.OK);                                          // cache-miss path: straight to SQL Server

        var token = (await login.ReadJsonAsync()).GetProperty("data").GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        (await client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.OK);

        var ready = await client.GetAsync("/health/ready");
        ready.StatusCode.Should().Be(HttpStatusCode.OK);                                          // Degraded still answers 200 ...
        (await ready.Content.ReadAsStringAsync()).Should().Be("Degraded");                        // ... but says so
    }
}