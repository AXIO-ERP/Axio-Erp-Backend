using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

using Nexora.Domain.Identity;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.IntegrationTests;

[Collection("api")]
public sealed class AuthEndpointsTests(NexoraApiFactory factory)
{
    // ── Login ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Login_returns_an_access_token_and_a_hardened_refresh_cookie()
    {
        var user = await factory.CreateUserAsync(RoleNames.Employee);

        var response = await factory.NewClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = (await response.ReadJsonAsync()).GetProperty("data");
        data.GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();
        data.GetProperty("user").GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Contain(RoleNames.Employee);

        var cookie = AuthHttp.RawRefreshCookie(response)!.ToLowerInvariant();
        cookie.Should().Contain("httponly");                 // JavaScript can never read it
        cookie.Should().Contain("secure");                   // Testing is not Development, so the safe default applies
        cookie.Should().Contain("samesite=strict");
        cookie.Should().Contain("path=/api/v1/auth");        // the browser sends it to the auth endpoints only
    }

    [Fact]
    public async Task Login_body_never_contains_the_refresh_token()
    {
        var user = await factory.CreateUserAsync(RoleNames.Employee);

        var response = await factory.NewClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password });

        var refresh = AuthHttp.ReadRefreshCookie(response)!;
        refresh.Should().NotBeNullOrEmpty();
        (await response.Content.ReadAsStringAsync()).Should().NotContain(refresh);
    }

    [Fact]
    public async Task Wrong_password_and_unknown_email_look_identical()
    {
        var user = await factory.CreateUserAsync(RoleNames.Employee);
        var client = factory.NewClient();

        var wrongPassword = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = "Wrong!Passw0rd#" });
        var unknownEmail = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@nexora.test", password = "Wrong!Passw0rd#" });

        wrongPassword.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        unknownEmail.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var a = (await wrongPassword.ReadJsonAsync()).GetProperty("error");
        var b = (await unknownEmail.ReadJsonAsync()).GetProperty("error");
        a.GetProperty("code").GetString().Should().Be("INVALID_CREDENTIALS");
        b.GetProperty("code").GetString().Should().Be("INVALID_CREDENTIALS");
        a.GetProperty("message").GetString().Should().Be(b.GetProperty("message").GetString());   // an attacker learns nothing
        AuthHttp.RawRefreshCookie(wrongPassword).Should().BeNull();
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_even_for_the_right_password()
    {
        var user = await factory.CreateUserAsync(RoleNames.Employee);
        var client = factory.NewClient();

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var wrong = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = "Wrong!Passw0rd#" });
            (await wrong.ErrorCodeAsync()).Should().Be("INVALID_CREDENTIALS");
        }

        var fifth = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = "Wrong!Passw0rd#" });
        (await fifth.ErrorCodeAsync()).Should().Be("ACCOUNT_LOCKED");                        // design 31.1: 5 attempts

        var correct = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password });
        correct.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await correct.ErrorCodeAsync()).Should().Be("ACCOUNT_LOCKED");
    }

    // ── Access token validation ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Protected_endpoint_without_a_token_returns_a_401_envelope()
    {
        var response = await factory.NewClient().GetAsync("/api/v1/warehouses");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var body = await response.ReadJsonAsync();
        body.GetProperty("success").GetBoolean().Should().BeFalse();
        body.GetProperty("error").GetProperty("code").GetString().Should().Be("UNAUTHORIZED");
    }

    [Fact]
    public async Task Garbage_token_returns_401()
    {
        var client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "this.is.not-a-jwt");

        (await client.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Token_signed_with_a_foreign_key_is_rejected()
    {
        var forged = ForgeToken("a-completely-different-signing-key-0123456789", DateTime.UtcNow.AddMinutes(15));
        var client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", forged);

        (await client.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Expired_token_returns_TOKEN_EXPIRED()
    {
        var expired = ForgeToken(NexoraApiFactory.SigningKey, DateTime.UtcNow.AddMinutes(-5));   // validly signed, but past the 30 s clock skew
        var client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", expired);

        var response = await client.GetAsync("/api/v1/auth/me");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await response.ErrorCodeAsync()).Should().Be("TOKEN_EXPIRED");
    }

    // ── /me and effective permissions ────────────────────────────────────────────────────────

    [Fact]
    public async Task Me_returns_roles_scopes_and_effective_permissions()
    {
        using var session = await factory.SignedInAsync(RoleNames.Warehouse);

        var me = (await session.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("data");

        me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Equal(RoleNames.Warehouse);
        var permissions = me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).ToList();
        permissions.Should().Contain(P.Inventory.StockRead).And.NotContain(P.Inventory.WarehouseCreate);
    }

    [Fact]
    public async Task Manager_permissions_follow_the_department_scope()
    {
        using var warehouseManager = await factory.SignedInAsync(RoleNames.Manager, ScopeCodes.Warehouse);
        using var unscopedManager = await factory.SignedInAsync(RoleNames.Manager);

        var scoped = await PermissionsOf(warehouseManager);
        var bare = await PermissionsOf(unscopedManager);

        scoped.Should().Contain(P.Inventory.WarehouseCreate).And.NotContain(P.Sales.OrderConfirm);   // only HIS department
        bare.Should().NotContain(P.Inventory.WarehouseCreate).And.NotContain(P.Sales.OrderConfirm);  // Manager without a scope: unscoped extras only
        bare.Should().Contain(P.Hr.LeaveApproveManager);
    }

    // ── Refresh rotation ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Refresh_rotates_the_cookie_and_returns_a_working_access_token()
    {
        using var session = await factory.SignedInAsync(RoleNames.Employee);
        var client = factory.NewClient();

        var response = await client.RefreshAsync(session.RefreshToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var rotated = AuthHttp.ReadRefreshCookie(response);
        rotated.Should().NotBeNullOrEmpty().And.NotBe(session.RefreshToken);

        var newAccess = (await response.ReadJsonAsync()).GetProperty("data").GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", newAccess);
        (await client.GetAsync("/api/v1/auth/me")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Replaying_a_rotated_refresh_token_revokes_the_whole_chain()
    {
        using var session = await factory.SignedInAsync(RoleNames.Employee);
        var client = factory.NewClient();

        var first = await client.RefreshAsync(session.RefreshToken);                    // legitimate: token #1 -> token #2
        var second = AuthHttp.ReadRefreshCookie(first)!;

        var replay = await client.RefreshAsync(session.RefreshToken);                   // the stolen copy of token #1 is replayed
        replay.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await replay.ErrorCodeAsync()).Should().Be("REFRESH_TOKEN_REUSED");

        var victim = await client.RefreshAsync(second);                                 // the legitimate owner is signed out too
        victim.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_without_a_cookie_returns_401()
    {
        var response = await factory.NewClient().PostAsync("/api/v1/auth/refresh", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await response.ErrorCodeAsync()).Should().Be("REFRESH_TOKEN_MISSING");
    }

    [Fact]
    public async Task Refresh_with_an_unknown_token_returns_401_and_deletes_the_cookie()
    {
        var response = await factory.NewClient().RefreshAsync("definitely-not-a-real-token");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await response.ErrorCodeAsync()).Should().Be("REFRESH_TOKEN_INVALID");
        AuthHttp.ReadRefreshCookie(response).Should().Be("");                           // an empty value + past expiry = delete the cookie
    }

    // ── Logout ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Logout_revokes_the_refresh_token()
    {
        using var session = await factory.SignedInAsync(RoleNames.Employee);
        var client = factory.NewClient();

        (await client.PostWithCookieAsync("/api/v1/auth/logout", session.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.RefreshAsync(session.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_all_revokes_every_session_of_the_user()
    {
        var user = await factory.CreateUserAsync(RoleNames.Employee);
        using var laptop = await factory.LoginAsync(user.Email, user.Password);
        using var phone = await factory.LoginAsync(user.Email, user.Password);

        (await laptop.Client.PostAsync("/api/v1/auth/logout-all", content: null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var client = factory.NewClient();
        (await client.RefreshAsync(laptop.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.RefreshAsync(phone.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Password change ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Changing_the_password_ends_every_session_and_the_new_password_works()
    {
        var user = await factory.CreateUserAsync(RoleNames.Employee);
        using var session = await factory.LoginAsync(user.Email, user.Password);
        const string newPassword = "N3w!Passw0rd#yz";

        var change = await session.Client.PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = user.Password, newPassword });
        change.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var client = factory.NewClient();
        (await client.RefreshAsync(session.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = user.Password })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = newPassword })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_weak_new_password_is_rejected_with_field_details_and_changes_nothing()
    {
        var user = await factory.CreateUserAsync(RoleNames.Employee);
        using var session = await factory.LoginAsync(user.Email, user.Password);

        var response = await session.Client.PostAsJsonAsync("/api/v1/auth/change-password",
            new { currentPassword = user.Password, newPassword = "short" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ErrorCodeAsync()).Should().Be("VALIDATION_ERROR");
        (await factory.NewClient().RefreshAsync(session.RefreshToken)).StatusCode.Should().Be(HttpStatusCode.OK);   // session untouched
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────

    private static async Task<List<string?>> PermissionsOf(Session s) =>
        (await s.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("data").GetProperty("permissions")
            .EnumerateArray().Select(p => p.GetString()).ToList();

    private static string ForgeToken(string signingKey, DateTime expiresUtc) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "nexora-api",
            Audience = "nexora-clients",
            Subject = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", Guid.NewGuid().ToString())]),
            NotBefore = expiresUtc.AddMinutes(-15),
            Expires = expiresUtc,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(System.Text.Encoding.UTF8.GetBytes(signingKey)), SecurityAlgorithms.HmacSha256)
        });
}