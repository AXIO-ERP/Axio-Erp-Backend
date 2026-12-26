using FluentAssertions;
using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

/// <summary>
/// Week 5 adds NO permission: the six codes below were seeded in Week 2. What these tests pin down is who gets which of them,
/// because "the person who orders is not the person who receives" is the whole point of splitting them.
/// </summary>
public class OrderingPermissionsTests
{
    private static HashSet<string> Resolve(string[] roleNames, params string[] scopes) =>
        EffectivePermissions.Resolve(roleNames.Select(r => (r, (IReadOnlyCollection<string>)RoleCatalog.Roles[r])), scopes);

    [Fact]
    public void The_Purchasing_role_orders_and_invoices_but_cannot_receive_goods()
    {
        var granted = Resolve([RoleNames.Purchasing]);

        granted.Should().Contain([Permissions.Purchasing.PoCreate, Permissions.Purchasing.PoRead, Permissions.Purchasing.InvoiceCreate, Permissions.Purchasing.InvoiceRead, Permissions.Purchasing.GrRead]);
        granted.Should().NotContain(Permissions.Purchasing.GrCreate);
    }

    [Fact]
    public void The_Warehouse_role_may_see_receipts_but_only_a_Warehouse_manager_records_them()
    {
        Resolve([RoleNames.Warehouse]).Should().Contain(Permissions.Purchasing.GrRead).And.NotContain(Permissions.Purchasing.GrCreate);
        Resolve([RoleNames.Manager], ScopeCodes.Warehouse).Should().Contain(Permissions.Purchasing.GrCreate);
    }

    [Fact]
    public void A_Warehouse_manager_can_read_an_order_to_see_what_to_receive_but_not_change_it()
    {
        var granted = Resolve([RoleNames.Manager], ScopeCodes.Warehouse);

        granted.Should().Contain(Permissions.Purchasing.PoRead);
        granted.Should().NotContain(Permissions.Purchasing.PoCreate);
    }

    [Fact]
    public void A_Warehouse_manager_cannot_create_orders_or_record_invoices()
    {
        var granted = Resolve([RoleNames.Manager], ScopeCodes.Warehouse);

        granted.Should().NotContain(Permissions.Purchasing.PoCreate);
        granted.Should().NotContain(Permissions.Purchasing.InvoiceCreate);
    }

    [Fact]
    public void A_Purchasing_manager_can_order_but_still_cannot_receive_what_was_ordered()
    {
        var granted = Resolve([RoleNames.Manager], ScopeCodes.Purchasing);

        granted.Should().Contain(Permissions.Purchasing.PoCreate);
        granted.Should().NotContain(Permissions.Purchasing.GrCreate);
    }

    [Fact]
    public void Finance_records_and_reads_supplier_invoices_but_does_not_order()
    {
        var granted = Resolve([RoleNames.Finance]);

        granted.Should().Contain([Permissions.Purchasing.InvoiceCreate, Permissions.Purchasing.InvoiceRead]);
        granted.Should().NotContain(Permissions.Purchasing.PoCreate);
        granted.Should().NotContain(Permissions.Purchasing.GrCreate);
    }

    [Fact]
    public void The_plain_Warehouse_role_cannot_read_orders_only_a_Warehouse_manager_can()
    {
        // 🟧 purchasing.po.read was added to the Warehouse SCOPE (a Manager's), not to the Warehouse ROLE: the clerk who files requests
        // and sees receipts does not get order access just because a manager who receives goods needs it.
        Resolve([RoleNames.Warehouse]).Should().NotContain(Permissions.Purchasing.PoRead);
    }

    [Fact]
    public void Order_access_is_unlocked_by_exactly_the_Purchasing_and_Warehouse_scopes()
    {
        RoleCatalog.ScopeIndex[Permissions.Purchasing.PoRead].Should().BeEquivalentTo(new[] { ScopeCodes.Purchasing, ScopeCodes.Warehouse });

        Resolve([RoleNames.Manager], ScopeCodes.Sales).Should().NotContain(Permissions.Purchasing.PoRead);
        Resolve([RoleNames.Manager], ScopeCodes.Finance).Should().NotContain(Permissions.Purchasing.PoRead);
        Resolve([RoleNames.Manager]).Should().NotContain(Permissions.Purchasing.PoRead, "a Manager with no scope sees no orders");
    }

    [Fact]
    public void Nobody_with_only_the_Employee_role_touches_purchasing_documents()
    {
        var granted = Resolve([RoleNames.Employee]);

        granted.Should().NotContain(Permissions.Purchasing.PoRead);
        granted.Should().NotContain(Permissions.Purchasing.GrRead);
        granted.Should().NotContain(Permissions.Purchasing.InvoiceRead);
    }
}
