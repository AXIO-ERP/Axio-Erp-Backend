using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Nexora.Domain.Identity;
using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.IntegrationTests;

[Collection("api")]
public sealed class RbacEndpointsTests(NexoraApiFactory factory)
{
    // ── The PRD matrix, end to end ───────────────────────────────────────────────────────────
    // Each row: who (role + optional Manager scope) calls what, and which status the permission model must produce.

    [Theory]
    [InlineData(RoleNames.Admin,      "",                 "GET",  "/api/v1/users",       HttpStatusCode.OK)]
    [InlineData(RoleNames.Admin,      "",                 "GET",  "/api/v1/audit-logs",  HttpStatusCode.OK)]
    [InlineData(RoleNames.Admin,      "",                 "GET",  "/api/v1/warehouses",  HttpStatusCode.Forbidden)]   // Admin administers the system, not the stock
    [InlineData(RoleNames.Ceo,        "",                 "GET",  "/api/v1/users",       HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Ceo,        "",                 "GET",  "/api/v1/audit-logs",  HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Employee,   "",                 "GET",  "/api/v1/warehouses",  HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Sales,      "",                 "GET",  "/api/v1/warehouses",  HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Finance,    "",                 "GET",  "/api/v1/warehouses",  HttpStatusCode.Forbidden)]
    [InlineData(RoleNames.Warehouse,  "",                 "GET",  "/api/v1/warehouses",  HttpStatusCode.OK)]
    [InlineData(RoleNames.Warehouse,  "",                 "POST", "/api/v1/warehouses",  HttpStatusCode.Forbidden)]   // read-only: creating warehouses is the Manager's job
    [InlineData(RoleNames.Manager,    "",                 "GET",  "/api/v1/warehouses",  HttpStatusCode.Forbidden)]   // a Manager without a scope manages nothing
    [InlineData(RoleNames.Manager,    ScopeCodes.Sales,   "GET",  "/api/v1/warehouses",  HttpStatusCode.Forbidden)]   // wrong department
    [InlineData(RoleNames.Manager,    ScopeCodes.Warehouse, "GET",  "/api/v1/warehouses", HttpStatusCode.OK)]
    [InlineData(RoleNames.Manager,    ScopeCodes.Warehouse, "POST", "/api/v1/warehouses", HttpStatusCode.Created)]
    public async Task Permission_matrix(string role, string scope, string method, string url, HttpStatusCode expected)
    {
        var scopes = scope.Length == 0 ? Array.Empty<string>() : new[] { scope };
        using var session = await factory.SignedInAsync(role, scopes);

        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method == "POST")
            request.Content = JsonContent.Create(new { code = "M" + Guid.NewGuid().ToString("N")[..10], name = "Matrix" });

        var response = await session.Client.SendAsync(request);

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.Forbidden)
            (await response.ErrorCodeAsync()).Should().Be("FORBIDDEN");        // the envelope, not an empty 403
    }

    // ── Changes take effect immediately (cache invalidation) ─────────────────────────────────

    [Fact]
    public async Task Changing_a_role_takes_effect_on_the_next_request_not_after_15_minutes()
    {
        using var admin = await factory.LoginAdminAsync();
        var roleId = await CreateRoleAsync(admin, [P.Inventory.WarehouseRead]);
        var user = await CreateUserWithRoleIdAsync(admin, roleId);
        using var session = await factory.LoginAsync(user.Email, user.Password);

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.OK);     // allowed; the permission set is now cached

        var revoke = await admin.Client.PutAsJsonAsync($"/api/v1/roles/{roleId}/permissions", new { permissionCodes = Array.Empty<string>() });
        revoke.StatusCode.Should().Be(HttpStatusCode.OK);

        // Same access token, still valid for 15 minutes: the JWT carries identity, NOT permissions.
        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Deactivating_a_user_ends_the_session_and_blocks_login()
    {
        using var admin = await factory.LoginAdminAsync();
        var user = await factory.CreateUserAsync(RoleNames.Employee);
        using var session = await factory.LoginAsync(user.Email, user.Password);

        var deactivate = await admin.Client.PostAsync($"/api/v1/users/{session.UserId}/deactivate", content: null);
        deactivate.StatusCode.Should().Be(HttpStatusCode.OK);

        (await factory.NewClient().RefreshAsync(session.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var login = await factory.NewClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password });
        login.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await login.ErrorCodeAsync()).Should().Be("INVALID_CREDENTIALS");                     // same message as a wrong password
    }

    [Fact]
    public async Task An_administrator_cannot_deactivate_themselves()
    {
        using var admin = await factory.LoginAdminAsync();

        var response = await admin.Client.PostAsync($"/api/v1/users/{admin.UserId}/deactivate", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("CANNOT_DEACTIVATE_SELF");
    }

    // ── Built-in roles ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Built_in_roles_cannot_be_changed_or_deleted()
    {
        using var admin = await factory.LoginAdminAsync();
        var ceoRoleId = await factory.RoleIdAsync(admin.Client, RoleNames.Ceo);

        var change = await admin.Client.PutAsJsonAsync($"/api/v1/roles/{ceoRoleId}/permissions", new { permissionCodes = Array.Empty<string>() });
        var delete = await admin.Client.DeleteAsync($"/api/v1/roles/{ceoRoleId}");

        change.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await change.ErrorCodeAsync()).Should().Be("ROLE_BUILT_IN");
        delete.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await delete.ErrorCodeAsync()).Should().Be("ROLE_BUILT_IN");
    }

    [Fact]
    public async Task A_role_with_an_unknown_permission_code_is_rejected()
    {
        using var admin = await factory.LoginAdminAsync();

        var response = await admin.Client.PostAsJsonAsync("/api/v1/roles", new { name = "Bad-" + Guid.NewGuid().ToString("N")[..8], permissionCodes = new[] { "inventory.warehouse.fly" } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ErrorCodeAsync()).Should().Be("VALIDATION_ERROR");
    }

    // ── User administration ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Creating_a_user_with_a_taken_email_returns_409()
    {
        using var admin = await factory.LoginAdminAsync();
        var existing = await factory.CreateUserAsync(RoleNames.Employee);

        var response = await admin.Client.PostAsJsonAsync("/api/v1/users", new
        {
            email = existing.Email.ToUpperInvariant(), fullName = "Twin", password = NexoraApiFactory.UserPassword,
            roleIds = new[] { await factory.RoleIdAsync(admin.Client, RoleNames.Employee) }
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ErrorCodeAsync()).Should().Be("USER_EMAIL_EXISTS");
    }

    [Fact]
    public async Task Creating_a_user_with_a_weak_password_returns_400_pointing_at_the_password_field()
    {
        using var admin = await factory.LoginAdminAsync();

        var response = await admin.Client.PostAsJsonAsync("/api/v1/users", new
        {
            email = $"weak.{Guid.NewGuid():N}@nexora.test", fullName = "Weak", password = "password",
            roleIds = new[] { await factory.RoleIdAsync(admin.Client, RoleNames.Employee) }
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var fields = (await response.ReadJsonAsync()).GetProperty("error").GetProperty("details").EnumerateArray()
            .Select(d => d.GetProperty("field").GetString()).ToList();
        fields.Should().Contain("password");
    }

    [Fact]
    public async Task A_user_without_any_role_cannot_be_created()
    {
        using var admin = await factory.LoginAdminAsync();

        var response = await admin.Client.PostAsJsonAsync("/api/v1/users", new
        {
            email = $"norole.{Guid.NewGuid():N}@nexora.test", fullName = "No Role", password = NexoraApiFactory.UserPassword, roleIds = Array.Empty<int>()
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task User_listing_never_exposes_credentials()
    {
        using var admin = await factory.LoginAdminAsync();

        var json = await (await admin.Client.GetAsync("/api/v1/users?page=1&pageSize=50")).Content.ReadAsStringAsync();

        json.ToLowerInvariant().Should().NotContain("passwordhash").And.NotContain("securitystamp");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────

    private static async Task<int> CreateRoleAsync(Session admin, string[] permissionCodes)
    {
        var response = await admin.Client.PostAsJsonAsync("/api/v1/roles", new { name = "Custom-" + Guid.NewGuid().ToString("N")[..8], permissionCodes });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetInt32();
    }

    private static async Task<TestUser> CreateUserWithRoleIdAsync(Session admin, int roleId)
    {
        var email = $"custom.{Guid.NewGuid():N}@nexora.test";
        var response = await admin.Client.PostAsJsonAsync("/api/v1/users", new
        {
            email, fullName = "Custom Role User", password = NexoraApiFactory.UserPassword, roleIds = new[] { roleId }
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return new TestUser((await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid(), email, NexoraApiFactory.UserPassword);
    }
}
