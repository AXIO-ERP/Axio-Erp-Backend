using FluentAssertions;
using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

/// <summary>The Manager + DepartmentScope rule of design 1.3, as a pure function: no database, no mocks.</summary>
public class EffectivePermissionsTests
{
    private static HashSet<string> Resolve(string[] roleNames, params string[] scopes) =>
        EffectivePermissions.Resolve(roleNames.Select(r => (r, (IReadOnlyCollection<string>)RoleCatalog.Roles[r])), scopes);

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
}
