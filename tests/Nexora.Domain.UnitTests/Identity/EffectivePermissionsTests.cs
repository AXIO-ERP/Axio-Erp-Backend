using FluentAssertions;

using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

/// <summary>The Manager + DepartmentScope rule of design 1.3, as a pure function: no database, no mocks.</summary>
public class EffectivePermissionsTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static HashSet<string> Resolve(string[] roleNames, params string[] scopes) =>
        EffectivePermissions.Resolve(roleNames.Select(r => (r, (IReadOnlyCollection<string>)RoleCatalog.Roles[r])), scopes);

    private static EffectivePermissionSet ResolveWithExceptions(string[] roleNames, string[] scopes, params PermissionOverride[] overrides) =>
        EffectivePermissions.Resolve(
            roleNames.Select(r => (r, (IReadOnlyCollection<string>)RoleCatalog.Roles[r])),
            scopes, overrides, Now);

    [Fact]
    public void Manager_with_Sales_scope_runs_sales_but_not_purchasing_or_stock()
    {
        var granted = Resolve([RoleNames.Manager], ScopeCodes.Sales);

        granted.Should().Contain(Permissions.Sales.OrderConfirm);
        granted.Should().NotContain(Permissions.Purchasing.PrApprove);
        granted.Should().NotContain(Permissions.Inventory.StockAdjust);
    }

    [Fact]
    public void Manager_with_Purchasing_scope_approves_purchase_requests_but_not_sales_orders()
    {
        var granted = Resolve([RoleNames.Manager], ScopeCodes.Purchasing);

        granted.Should().Contain(Permissions.Purchasing.PrApprove);
        granted.Should().NotContain(Permissions.Sales.OrderConfirm);
        granted.Should().NotContain(Permissions.Purchasing.GrCreate);          // receiving goods is the Warehouse scope
    }

    [Fact]
    public void Manager_with_Warehouse_scope_receives_goods_but_cannot_approve_purchase_requests()
    {
        var granted = Resolve([RoleNames.Manager], ScopeCodes.Warehouse);

        granted.Should().Contain(Permissions.Purchasing.GrCreate);
        granted.Should().NotContain(Permissions.Purchasing.PrApprove);
    }

    [Fact]
    public void Manager_without_any_scope_only_gets_the_unscoped_permissions() =>
        Resolve([RoleNames.Manager]).Should().BeEquivalentTo([Permissions.Hr.LeaveApproveManager, Permissions.Ai.CopilotAsk]);

    [Fact]
    public void Every_manager_approves_leave_of_direct_reports_whatever_the_scope() =>
        Resolve([RoleNames.Manager], ScopeCodes.Sales).Should().Contain(Permissions.Hr.LeaveApproveManager);

    [Fact]
    public void A_permission_shared_by_scopes_is_unlocked_by_any_of_them() =>
        Resolve([RoleNames.Manager], ScopeCodes.Sales).Should().Contain(Permissions.Inventory.ProductRead);

    [Fact]
    public void Two_scopes_give_the_union_and_nothing_more()
    {
        var granted = Resolve([RoleNames.Manager], ScopeCodes.Sales, ScopeCodes.Warehouse);

        granted.Should().Contain(Permissions.Sales.OrderConfirm).And.Contain(Permissions.Inventory.StockAdjust);
        granted.Should().NotContain(Permissions.Purchasing.PrApprove);
    }

    [Fact]
    public void Scope_gating_applies_to_the_Manager_role_only()
    {
        var granted = Resolve([RoleNames.Manager, RoleNames.Finance], ScopeCodes.Sales);

        granted.Should().Contain(Permissions.Finance.ReportRead);               // from Finance: never gated
        granted.Should().Contain(Permissions.Sales.OrderConfirm);               // from Manager + Sales
    }

    [Fact]
    public void Employee_can_only_submit_leave_and_record_attendance() =>
        Resolve([RoleNames.Employee]).Should().BeEquivalentTo([Permissions.Hr.LeaveSubmit, Permissions.Hr.AttendanceRecord]);

    [Fact]
    public void A_user_without_roles_has_no_permissions() =>
        Resolve([]).Should().BeEmpty();

    // ── User permission exceptions ───────────────────────────────────────────────────────────

    [Fact]
    public void A_grant_adds_a_permission_no_role_provides()
    {
        var result = ResolveWithExceptions([RoleNames.Employee], [],
            new PermissionOverride(Permissions.Inventory.WarehouseRead, PermissionEffect.Grant, null));

        result.Managed.Should().NotContain(Permissions.Inventory.WarehouseRead);
        result.ActiveGrants.Should().Contain(Permissions.Inventory.WarehouseRead);
        result.Effective.Should().Contain(Permissions.Inventory.WarehouseRead);
    }

    [Fact]
    public void A_deny_removes_a_permission_inherited_from_one_role()
    {
        var result = ResolveWithExceptions([RoleNames.Sales], [],
            new PermissionOverride(Permissions.Crm.CustomerRead, PermissionEffect.Deny, null));

        result.Managed.Should().Contain(Permissions.Crm.CustomerRead);
        result.Effective.Should().NotContain(Permissions.Crm.CustomerRead);
    }

    [Fact]
    public void A_deny_removes_a_permission_inherited_from_multiple_roles()
    {
        var result = ResolveWithExceptions([RoleNames.Manager, RoleNames.Warehouse], [ScopeCodes.Warehouse],
            new PermissionOverride(Permissions.Inventory.ProductRead, PermissionEffect.Deny, null));

        result.Managed.Should().Contain(Permissions.Inventory.ProductRead);
        result.ActiveDenies.Should().Contain(Permissions.Inventory.ProductRead);
        result.Effective.Should().NotContain(Permissions.Inventory.ProductRead);
    }

    [Fact]
    public void A_deny_overrides_a_simultaneous_grant()
    {
        var result = ResolveWithExceptions([RoleNames.Employee], [],
            new PermissionOverride(Permissions.Inventory.WarehouseRead, PermissionEffect.Grant, null),
            new PermissionOverride(Permissions.Inventory.WarehouseRead, PermissionEffect.Deny, null));

        result.ActiveGrants.Should().Contain(Permissions.Inventory.WarehouseRead);
        result.ActiveDenies.Should().Contain(Permissions.Inventory.WarehouseRead);
        result.Effective.Should().NotContain(Permissions.Inventory.WarehouseRead);
    }

    [Fact]
    public void An_expired_grant_is_ignored()
    {
        var result = ResolveWithExceptions([RoleNames.Employee], [],
            new PermissionOverride(Permissions.Inventory.WarehouseRead, PermissionEffect.Grant, Now.AddSeconds(-1)));

        result.ActiveGrants.Should().BeEmpty();
        result.Effective.Should().NotContain(Permissions.Inventory.WarehouseRead);
    }

    [Fact]
    public void An_expired_deny_is_ignored()
    {
        var result = ResolveWithExceptions([RoleNames.Sales], [],
            new PermissionOverride(Permissions.Crm.CustomerRead, PermissionEffect.Deny, Now.AddSeconds(-1)));

        result.ActiveDenies.Should().BeEmpty();
        result.Effective.Should().Contain(Permissions.Crm.CustomerRead);
    }

    [Fact]
    public void A_non_expiring_exception_stays_active()
    {
        var result = ResolveWithExceptions([RoleNames.Sales], [],
            new PermissionOverride(Permissions.Crm.CustomerRead, PermissionEffect.Deny, null));

        result.ActiveDenies.Should().Contain(Permissions.Crm.CustomerRead);
        result.Effective.Should().NotContain(Permissions.Crm.CustomerRead);
    }

    [Fact]
    public void Exceptions_do_not_change_scope_gated_managed_permissions()
    {
        // A Manager without the Warehouse scope does not manage stock through the Manager role,
        // but an explicit Grant may add that one permission; the Managed set stays untouched.
        var result = ResolveWithExceptions([RoleNames.Manager], [],
            new PermissionOverride(Permissions.Inventory.StockAdjust, PermissionEffect.Grant, null));

        result.Managed.Should().NotContain(Permissions.Inventory.StockAdjust);
        result.Effective.Should().Contain(Permissions.Inventory.StockAdjust);
    }
}