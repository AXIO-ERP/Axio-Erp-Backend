using FluentAssertions;
using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

/// <summary>The Manager + DepartmentScope rule of design 1.3, as a pure function: no database, no mocks.</summary>
public class EffectivePermissionsTests
{
    private static HashSet<string> Resolve(string[] roleNames, params string[] scopes) =>
        EffectivePermissions.Resolve(roleNames.Select(r => (r, (IReadOnlyCollection<string>)Nexora.Domain.Identity.RoleCatalog.Roles[r])), scopes);

    [Fact]
    public void Manager_with_Sales_scope_runs_sales_but_not_purchasing_or_stock()
    {
        var granted = Resolve([Nexora.Domain.Identity.Permissions.RoleNames.Manager], Nexora.Domain.Identity.Permissions.ScopeCodes.Sales);

        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Sales.OrderConfirm);
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Purchasing.PrApprove);
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Inventory.StockAdjust);
    }

    [Fact]
    public void Manager_with_Purchasing_scope_approves_purchase_requests_but_not_sales_orders()
    {
        var granted = Resolve([Nexora.Domain.Identity.Permissions.RoleNames.Manager], Nexora.Domain.Identity.Permissions.ScopeCodes.Purchasing);

        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Purchasing.PrApprove);
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Sales.OrderConfirm);
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Purchasing.GrCreate); // receiving goods is the Warehouse scope
    }

    [Fact]
    public void Manager_with_Warehouse_scope_receives_goods_but_cannot_approve_purchase_requests()
    {
        var granted = Resolve([Nexora.Domain.Identity.Permissions.RoleNames.Manager], Nexora.Domain.Identity.Permissions.ScopeCodes.Warehouse);

        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Purchasing.GrCreate);
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Purchasing.PrApprove);
    }

    [Fact]
    public void Manager_with_Finance_scope_sees_financial_reports_but_not_sales()
    {
        var granted = Resolve([Nexora.Domain.Identity.Permissions.RoleNames.Manager], Nexora.Domain.Identity.Permissions.ScopeCodes.Finance);

        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Finance.ReportRead);
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Sales.OrderConfirm);
    }

    [Fact]
    public void Manager_without_scope_gets_only_unscoped_permissions()
    {
        var granted = Resolve([Nexora.Domain.Identity.Permissions.RoleNames.Manager]);

        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Hr.LeaveApproveManager);
        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Ai.CopilotAsk);
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Sales.OrderRead); // scoped permission
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Purchasing.GrCreate);
    }

    [Fact]
    public void Non_manager_roles_ignore_scopes()
    {
        var granted = Resolve([Nexora.Domain.Identity.Permissions.RoleNames.Sales], Nexora.Domain.Identity.Permissions.ScopeCodes.Finance); // irrelevant scope for Sales

        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Sales.OrderCreate);
        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Inventory.ProductRead);
        granted.Should().NotBeEmpty();
    }

    [Fact]
    public void Multiple_roles_and_scopes_combine_correctly()
    {
        var granted = Resolve(
            [Nexora.Domain.Identity.Permissions.RoleNames.Manager, Nexora.Domain.Identity.Permissions.RoleNames.Sales],
            Nexora.Domain.Identity.Permissions.ScopeCodes.Warehouse, Nexora.Domain.Identity.Permissions.ScopeCodes.Sales);

        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Purchasing.GrCreate); // Manager + Warehouse
        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Sales.OrderCreate);   // Sales role
        granted.Should().Contain(Nexora.Domain.Identity.Permissions.Inventory.ProductRead); // both have it
        granted.Should().NotContain(Nexora.Domain.Identity.Permissions.Purchasing.PrApprove); // Manager needs Purchasing scope
    }
}