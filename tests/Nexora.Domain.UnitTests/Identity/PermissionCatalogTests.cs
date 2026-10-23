using FluentAssertions;
using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

/// <summary>Guards the single source of truth for permission codes (design 13.3).</summary>
public class PermissionCatalogTests
{
    [Fact]
    public void Catalog_is_not_empty_and_has_unique_codes() =>
        Nexora.Domain.Identity.Permissions.All.Should().NotBeEmpty().And.OnlyHaveUniqueItems();

    [Fact]
    public void Every_code_follows_the_module_resource_action_pattern() =>
        Nexora.Domain.Identity.Permissions.All.Should().OnlyContain(code => Nexora.Domain.Identity.Permission.IsWellFormed(code));

    [Fact]
    public void Design_codes_are_present_verbatim()
    {
        // Codes the System Design spells out. If someone renames one, this test fails first.
        Nexora.Domain.Identity.Permissions.All.Should().Contain(
        [
            "inventory.product.create", "purchasing.pr.approve", "hr.leave.approve.hr", "sales.order.confirm"
        ]);
    }

    [Fact]
    public void All_nine_built_in_roles_have_a_permission_set() =>
        Nexora.Domain.Identity.RoleCatalog.Roles.Keys.Should().BeEquivalentTo(Nexora.Domain.Identity.Permissions.RoleNames.BuiltIn);

    [Theory]
    [InlineData("Admin")]
    [InlineData("CEO")]
    [InlineData("Manager")]
    [InlineData("HR")]
    [InlineData("Sales")]
    [InlineData("Warehouse")]
    [InlineData("Purchasing")]
    [InlineData("Finance")]
    [InlineData("Employee")]
    public void A_role_only_references_codes_that_exist_and_has_no_duplicates(string role)
    {
        var codes = Nexora.Domain.Identity.RoleCatalog.Roles[role];

        codes.Should().BeSubsetOf(Nexora.Domain.Identity.Permissions.All);
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Every_permission_is_granted_to_at_least_one_role()
    {
        var granted = Nexora.Domain.Identity.RoleCatalog.Roles.Values.SelectMany(v => v).ToHashSet();

        Nexora.Domain.Identity.Permissions.All.Where(code => !granted.Contains(code)).Should().BeEmpty("a permission nobody can hold is dead weight");
    }

    [Fact]
    public void Everything_a_scoped_manager_can_get_is_part_of_the_Manager_role() =>
        Nexora.Domain.Identity.RoleCatalog.ManagerScopes.Values.SelectMany(v => v).Should().BeSubsetOf(Nexora.Domain.Identity.RoleCatalog.Roles[Nexora.Domain.Identity.Permissions.RoleNames.Manager]);

    [Fact]
    public void Admin_manages_access_but_has_no_business_permissions()
    {
        var admin = Nexora.Domain.Identity.RoleCatalog.Roles[Nexora.Domain.Identity.Permissions.RoleNames.Admin];

        admin.Should().Contain(Nexora.Domain.Identity.Permissions.Identity.AuditRead);
        admin.Should().NotContain(Nexora.Domain.Identity.Permissions.Inventory.ProductRead);
        admin.Should().NotContain(Nexora.Domain.Identity.Permissions.Sales.OrderConfirm);
    }
}