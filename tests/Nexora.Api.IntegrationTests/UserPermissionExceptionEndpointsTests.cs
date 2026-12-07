using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

using Nexora.Domain.Identity;

using StackExchange.Redis;

using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Api.IntegrationTests;

[Collection("api")]
public sealed class UserPermissionExceptionEndpointsTests(NexoraApiFactory factory)
{
    private static string Key(Guid userId) => $"user:{userId}:permissions";

    // ── CRUD ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_administrator_can_create_a_grant_and_read_it_back()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);

        var created = await CreateAsync(admin, target.Id, permissionId, "Grant", "Temporary reporting access");

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await created.ReadJsonAsync();
        body.GetProperty("data").GetProperty("effect").GetString().Should().Be("Grant");
        body.GetProperty("data").GetProperty("permissionCode").GetString().Should().Be(P.Inventory.WarehouseRead);

        var list = await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/users/{target.Id}/permission-exceptions");
        list.GetProperty("data").EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("permissionCode").GetString().Should().Be(P.Inventory.WarehouseRead);
    }

    [Fact]
    public async Task An_administrator_can_update_and_delete_an_exception()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        var exceptionId = await CreateExceptionIdAsync(admin, target.Id, permissionId, "Grant", "Initial");

        var updated = await admin.Client.PutAsJsonAsync($"/api/v1/users/{target.Id}/permission-exceptions/{exceptionId}",
            new { effect = "Deny", reason = "Changed", expiresAtUtc = DateTime.UtcNow.AddDays(2) });

        updated.StatusCode.Should().Be(HttpStatusCode.OK);
        (await updated.ReadJsonAsync()).GetProperty("data").GetProperty("effect").GetString().Should().Be("Deny");

        var deleted = await admin.Client.DeleteAsync($"/api/v1/users/{target.Id}/permission-exceptions/{exceptionId}");
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var list = await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/users/{target.Id}/permission-exceptions");
        list.GetProperty("data").GetArrayLength().Should().Be(0);
    }

    // ── Authorization and privilege escalation ───────────────────────────────────────────────

    [Fact]
    public async Task An_actor_without_the_management_permission_cannot_mutate_exceptions()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        var exceptionId = await CreateExceptionIdAsync(admin, target.Id, permissionId, "Grant", "Existing");

        using var warehouse = await factory.SignedInAsync(RoleNames.Warehouse);

        (await CreateAsync(warehouse, target.Id, permissionId, "Grant", "No")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await warehouse.Client.PutAsJsonAsync($"/api/v1/users/{target.Id}/permission-exceptions/{exceptionId}",
            new { effect = "Deny", reason = "No" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await warehouse.Client.DeleteAsync($"/api/v1/users/{target.Id}/permission-exceptions/{exceptionId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await warehouse.Client.GetAsync($"/api/v1/users/{target.Id}/permission-exceptions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await warehouse.Client.GetAsync($"/api/v1/users/{target.Id}/effective-permissions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_administrator_cannot_manage_their_own_exceptions()
    {
        using var admin = await factory.LoginAdminAsync();
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);

        var response = await CreateAsync(admin, admin.UserId, permissionId, "Grant", "Self escalation");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.ErrorCodeAsync()).Should().Be("FORBIDDEN");
    }

    [Fact]
    public async Task A_protected_administration_permission_cannot_be_granted_through_an_exception()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Identity.UserPermissionExceptionManage);

        var response = await CreateAsync(admin, target.Id, permissionId, "Grant", "Circular escalation");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("PERMISSION_EXCEPTION_PROTECTED");
    }

    // ── Validation ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Unknown_target_user_permission_and_duplicates_are_rejected()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);

        (await CreateAsync(admin, Guid.NewGuid(), permissionId, "Grant", "Ghost user")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CreateAsync(admin, target.Id, 999_999, "Grant", "Ghost permission")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await CreateAsync(admin, target.Id, permissionId, "Grant", "First")).StatusCode.Should().Be(HttpStatusCode.Created);
        var duplicate = await CreateAsync(admin, target.Id, permissionId, "Deny", "Second");
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicate.ErrorCodeAsync()).Should().Be("PERMISSION_EXCEPTION_EXISTS");
    }

    [Theory]
    [InlineData("Allow", "Reason")]
    [InlineData("Grant", "   ")]
    public async Task Invalid_effect_or_reason_is_a_validation_error(string effect, string reason)
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);

        var response = await CreateAsync(admin, target.Id, permissionId, effect, reason);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ErrorCodeAsync()).Should().Be("VALIDATION_ERROR");
    }

    [Fact]
    public async Task An_expiry_in_the_past_is_rejected()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);

        var response = await CreateAsync(admin, target.Id, permissionId, "Grant", "Already expired", DateTime.UtcNow.AddMinutes(-5));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ErrorCodeAsync()).Should().Be("PERMISSION_EXCEPTION_EXPIRY_INVALID");
    }

    [Fact]
    public async Task Update_and_delete_are_scoped_to_the_route_user()
    {
        using var admin = await factory.LoginAdminAsync();
        var owner = await factory.CreateUserAsync(RoleNames.Employee);
        var other = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        var exceptionId = await CreateExceptionIdAsync(admin, owner.Id, permissionId, "Grant", "Owned by first user");

        var update = await admin.Client.PutAsJsonAsync($"/api/v1/users/{other.Id}/permission-exceptions/{exceptionId}",
            new { effect = "Deny", reason = "Hijack" });
        var delete = await admin.Client.DeleteAsync($"/api/v1/users/{other.Id}/permission-exceptions/{exceptionId}");

        update.StatusCode.Should().Be(HttpStatusCode.NotFound);
        delete.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Effective permissions, cache and expiry ──────────────────────────────────────────────

    [Fact]
    public async Task Effective_permissions_show_managed_grants_denies_and_the_final_set()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var grantId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        var denyId = await PermissionIdAsync(admin, P.Hr.LeaveSubmit);

        await CreateAsync(admin, target.Id, grantId, "Grant", "Extra access");
        await CreateAsync(admin, target.Id, denyId, "Deny", "Temporary removal");

        var body = await admin.Client.GetFromJsonAsync<JsonElement>($"/api/v1/users/{target.Id}/effective-permissions");
        var data = body.GetProperty("data");

        data.GetProperty("managedPermissions").EnumerateArray().Select(x => x.GetString())
            .Should().Contain(P.Hr.LeaveSubmit).And.NotContain(P.Inventory.WarehouseRead);
        data.GetProperty("activeGrants").EnumerateArray().Select(x => x.GetString())
            .Should().Contain(P.Inventory.WarehouseRead);
        data.GetProperty("activeDenies").EnumerateArray().Select(x => x.GetString())
            .Should().Contain(P.Hr.LeaveSubmit);
        data.GetProperty("effectivePermissions").EnumerateArray().Select(x => x.GetString())
            .Should().Contain(P.Inventory.WarehouseRead).And.NotContain(P.Hr.LeaveSubmit);
    }

    [Fact]
    public async Task Creating_an_exception_invalidates_only_the_target_users_cache()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var bystander = await factory.CreateUserAsync(RoleNames.Employee);

        using var targetSession = await factory.LoginAsync(target.Email, target.Password);
        using var bystanderSession = await factory.LoginAsync(bystander.Email, bystander.Password);

        await using var redis = await ConnectionMultiplexer.ConnectAsync(factory.RedisConnectionString);
        var db = redis.GetDatabase();
        (await db.KeyExistsAsync(Key(target.Id))).Should().BeTrue();
        (await db.KeyExistsAsync(Key(bystander.Id))).Should().BeTrue();

        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        await CreateAsync(admin, target.Id, permissionId, "Grant", "Temporary access");

        (await db.KeyExistsAsync(Key(target.Id))).Should().BeFalse("the changed user must resolve fresh permissions");
        (await db.KeyExistsAsync(Key(bystander.Id))).Should().BeTrue("nothing changed for the other user");
    }

    [Fact]
    public async Task A_grant_takes_effect_immediately_and_a_delete_removes_it_again()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        using var session = await factory.LoginAsync(target.Email, target.Password);

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.Forbidden);   // permission set now cached

        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        var exceptionId = await CreateExceptionIdAsync(admin, target.Id, permissionId, "Grant", "Temporary warehouse access");

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await admin.Client.DeleteAsync($"/api/v1/users/{target.Id}/permission-exceptions/{exceptionId}")).EnsureSuccessStatusCode();

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_permission_cache_never_outlives_an_exception_expiry()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        var expiresAtUtc = DateTime.UtcNow.AddMinutes(2);

        await CreateAsync(admin, target.Id, permissionId, "Grant", "Short-lived", expiresAtUtc);

        using var session = await factory.LoginAsync(target.Email, target.Password);       // repopulates the cache

        await using var redis = await ConnectionMultiplexer.ConnectAsync(factory.RedisConnectionString);
        var ttl = await redis.GetDatabase().KeyTimeToLiveAsync(Key(target.Id));

        ttl.Should().NotBeNull();
        ttl!.Value.Should().BeGreaterThan(TimeSpan.Zero).And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task An_expired_grant_stops_granting_after_the_cache_ttl()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        using var session = await factory.LoginAsync(target.Email, target.Password);
        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        await CreateAsync(admin, target.Id, permissionId, "Grant", "Very short access", DateTime.UtcNow.AddSeconds(2));

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.OK);

        await Task.Delay(TimeSpan.FromSeconds(3));

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_expired_deny_stops_denying_after_the_cache_ttl()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Warehouse);
        using var session = await factory.LoginAsync(target.Email, target.Password);
        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.OK);

        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        await CreateAsync(admin, target.Id, permissionId, "Deny", "Very short removal", DateTime.UtcNow.AddSeconds(2));

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await Task.Delay(TimeSpan.FromSeconds(3));

        (await session.Client.GetAsync("/api/v1/warehouses")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Audit ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Creating_updating_and_deleting_an_exception_is_audited()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        var exceptionId = await CreateExceptionIdAsync(admin, target.Id, permissionId, "Grant", "Initial reason");

        (await admin.Client.PutAsJsonAsync($"/api/v1/users/{target.Id}/permission-exceptions/{exceptionId}",
            new { effect = "Deny", reason = "Changed reason" })).EnsureSuccessStatusCode();
        (await admin.Client.DeleteAsync($"/api/v1/users/{target.Id}/permission-exceptions/{exceptionId}")).EnsureSuccessStatusCode();

        var body = await admin.Client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/audit-logs?entityType=UserPermissionException&entityId={exceptionId}&pageSize=100");
        var rows = body.GetProperty("data").EnumerateArray().ToList();

        rows.Select(r => r.GetProperty("action").GetString()).Should().Contain(
        [
            "UserPermissionException.Created", "UserPermissionException.Updated", "UserPermissionException.Deleted"
        ]);

        var updated = rows.Single(r => r.GetProperty("action").GetString() == "UserPermissionException.Updated");
        updated.GetProperty("oldValues").GetProperty("Reason").GetString().Should().Be("Initial reason");
        updated.GetProperty("newValues").GetProperty("Reason").GetString().Should().Be("Changed reason");

        var deleted = rows.Single(r => r.GetProperty("action").GetString() == "UserPermissionException.Deleted");
        deleted.GetProperty("oldValues").GetProperty("Reason").GetString().Should().Be("Changed reason");
    }

    [Fact]
    public async Task A_rejected_exception_mutation_creates_no_audit_record()
    {
        using var admin = await factory.LoginAdminAsync();
        var target = await factory.CreateUserAsync(RoleNames.Employee);
        var permissionId = await PermissionIdAsync(admin, P.Inventory.WarehouseRead);
        await CreateExceptionIdAsync(admin, target.Id, permissionId, "Grant", "Initial");
        var before = await CountCreatedExceptionAuditsAsync(admin);

        var duplicate = await CreateAsync(admin, target.Id, permissionId, "Deny", "Duplicate");
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await CountCreatedExceptionAuditsAsync(admin)).Should().Be(before, "the rejected duplicate must not be audited as a success");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────

    private static Task<HttpResponseMessage> CreateAsync(Session admin, Guid userId, int permissionId,
        string effect, string reason, DateTime? expiresAtUtc = null) =>
        admin.Client.PostAsJsonAsync($"/api/v1/users/{userId}/permission-exceptions",
            new { permissionId, effect, reason, expiresAtUtc });

    private static async Task<Guid> CreateExceptionIdAsync(Session admin, Guid userId, int permissionId,
        string effect, string reason, DateTime? expiresAtUtc = null)
    {
        var response = await CreateAsync(admin, userId, permissionId, effect, reason, expiresAtUtc);
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();
    }

    private static async Task<int> CountCreatedExceptionAuditsAsync(Session admin)
    {
        var body = await admin.Client.GetFromJsonAsync<JsonElement>(
            "/api/v1/audit-logs?entityType=UserPermissionException&pageSize=100");
        return body.GetProperty("data").EnumerateArray()
            .Count(r => r.GetProperty("action").GetString() == "UserPermissionException.Created");
    }

    private static async Task<int> PermissionIdAsync(Session admin, string code)
    {
        var body = await admin.Client.GetFromJsonAsync<JsonElement>("/api/v1/permissions");
        return body.GetProperty("data").EnumerateArray()
            .Single(p => p.GetProperty("code").GetString() == code)
            .GetProperty("id").GetInt32();
    }
}