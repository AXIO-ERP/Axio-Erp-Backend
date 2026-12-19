using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Infrastructure;
using Nexora.Infrastructure.Persistence.Identity;
using Nexora.Infrastructure.Persistence.Inventory;
using Nexora.Infrastructure.Persistence.Platform;
using Nexora.Infrastructure.Persistence.Purchasing;

using Testcontainers.MsSql;
using Testcontainers.Redis;

namespace Nexora.Api.IntegrationTests;

public sealed class NexoraApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@nexora.test";
    public const string AdminPassword = "Adm1n!Passw0rd#";
    public const string UserPassword = "Us3r!Passw0rd#x";
    public const string SigningKey = "integration-tests-signing-key-0123456789-abcdef";   // >= 32 chars; tests also sign tokens with it

    private readonly MsSqlContainer _sql = new MsSqlBuilder(
        "mcr.microsoft.com/mssql/server:2022-latest")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder(
        "redis:7-alpine")
        .Build();

    private readonly ConcurrentDictionary<string, int> _roleIds = new();

    public string RedisConnectionString => _redis.GetConnectionString();

    /// <summary>Week 4: the Worker tests point a second host (the Worker) at the same database.</summary>
    public string SqlConnectionString => _sql.GetConnectionString();


    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // UseSetting (not ConfigureAppConfiguration): Program.cs reads these eagerly while building.
        builder.UseSetting("ConnectionStrings:Default", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString());
        builder.UseSetting("Jwt:SigningKey", SigningKey);
        builder.UseSetting("Auth:RefreshReuseGraceSeconds", "0");          // a replayed token is theft, immediately (no 10 s grace in tests)
        builder.UseSetting("RateLimiting:LoginPermitPerMinute", "10000");  // tests log in a lot from one IP
        builder.UseSetting("Seeding:AdminEmail", AdminEmail);
        builder.UseSetting("Seeding:AdminPassword", AdminPassword);
    }

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_sql.StartAsync(), _redis.StartAsync());        // must finish before Services is touched

        using var scope = Services.CreateScope();
        var sp = scope.ServiceProvider;
        // Week 3: ORDER MATTERS. Inventory tables now point at identity.Users (CreatedByUserId, AdjustedByUserId), so Identity goes first.
        await sp.GetRequiredService<AppIdentityDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<PurchasingDbContext>().Database.MigrateAsync();
        await sp.GetRequiredService<PlatformDbContext>().Database.MigrateAsync();
        await Services.SeedIdentityAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await _sql.DisposeAsync();
        await _redis.DisposeAsync();
    }

    /// <summary>Runs code inside a fresh dependency-injection scope: what one HTTP request would get, minus the HTTP. Week 3: how tests call in-process contracts such as IStockReservationService.</summary>
    public async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    // ── Helpers used by every test class ──────────────────────────────────────────────────────

    /// <summary>A client that does NOT manage cookies: tests send the refresh cookie by hand, so they see exactly what a browser would.</summary>
    public HttpClient NewClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });

    public async Task<Session> LoginAsync(string email, string password)
    {
        var client = NewClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();

        var data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        var accessToken = data.GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return new Session(client, accessToken, AuthHttp.ReadRefreshCookie(response)!, data.GetProperty("user"));
    }

    public Task<Session> LoginAdminAsync() => LoginAsync(AdminEmail, AdminPassword);

    /// <summary>Creates a user through the real admin endpoint, with one built-in role and optional department scopes.</summary>
    public async Task<TestUser> CreateUserAsync(string roleName, params string[] scopes)
    {
        using var admin = await LoginAdminAsync();
        var roleId = await RoleIdAsync(admin.Client, roleName);
        var email = $"{roleName.ToLowerInvariant()}.{Guid.NewGuid():N}@nexora.test";

        var response = await admin.Client.PostAsJsonAsync("/api/v1/users", new
        {
            email,
            fullName = $"Test {roleName}",
            password = UserPassword,
            roleIds = new[] { roleId },
            scopes
        });
        response.EnsureSuccessStatusCode();

        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetGuid();
        return new TestUser(id, email, UserPassword);
    }

    /// <summary>Create a user, sign in, return a client that carries that user's bearer token.</summary>
    public async Task<Session> SignedInAsync(string roleName, params string[] scopes)
    {
        var user = await CreateUserAsync(roleName, scopes);
        return await LoginAsync(user.Email, user.Password);
    }

    public async Task<int> RoleIdAsync(HttpClient adminClient, string roleName)
    {
        if (_roleIds.TryGetValue(roleName, out var cached)) return cached;

        var body = await adminClient.GetFromJsonAsync<JsonElement>("/api/v1/roles");
        foreach (var role in body.GetProperty("data").EnumerateArray())
            _roleIds[role.GetProperty("name").GetString()!] = role.GetProperty("id").GetInt32();

        return _roleIds[roleName];
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<NexoraApiFactory> { }