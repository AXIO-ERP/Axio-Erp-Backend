using FluentAssertions;

using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

/// <summary>Guards the single source of truth for permission codes (design 13.3).</summary>
public class PermissionCatalogTests
{
    [Fact]
    public void Catalog_is_not_empty_and_has_unique_codes() =>
        Permissions.All.Should().NotBeEmpty().And.OnlyHaveUniqueItems();

    [Fact]
    public void Every_code_follows_the_module_resource_action_pattern() =>
        Permissions.All.Should().OnlyContain(code => Permission.IsWellFormed(code));

    [Fact]
    public void Design_codes_are_present_verbatim()
    {
        // Codes the System Design spells out. If someone renames one, this test fails first.
        Permissions.All.Should().Contain(
        [
            "inventory.product.create", "purchasing.pr.approve", "hr.leave.approve.hr", "sales.order.confirm"
        ]);
    }

    [Fact]
    public void All_nine_built_in_roles_have_a_permission_set() =>
        RoleCatalog.Roles.Keys.Should().BeEquivalentTo(RoleNames.BuiltIn);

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
        var codes = RoleCatalog.Roles[role];

        codes.Should().BeSubsetOf(Permissions.All);
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Every_permission_is_granted_to_at_least_one_role()
    {
        var granted = RoleCatalog.Roles.Values.SelectMany(v => v).ToHashSet();

        Permissions.All.Where(code => !granted.Contains(code)).Should().BeEmpty("a permission nobody can hold is dead weight");
    }

    [Fact]
    public void Everything_a_scoped_manager_can_get_is_part_of_the_Manager_role() =>
        RoleCatalog.ManagerScopes.Values.SelectMany(v => v).Should().BeSubsetOf(RoleCatalog.Roles[RoleNames.Manager]);

    [Fact]
    public void Admin_manages_access_but_has_no_business_permissions()
    {
        var admin = RoleCatalog.Roles[RoleNames.Admin];

        admin.Should().Contain(Permissions.Identity.AuditRead);
        admin.Should().NotContain(Permissions.Inventory.ProductRead);
        admin.Should().NotContain(Permissions.Sales.OrderConfirm);
    }

    [Fact]
    public void Permission_exceptions_are_viewable_by_admin_and_management_cannot_be_self_granted()
    {
        Permissions.All.Should().Contain(Permissions.Identity.UserPermissionExceptionView)
            .And.Contain(Permissions.Identity.UserPermissionExceptionManage);
        RoleCatalog.Roles[RoleNames.Admin].Should().Contain(
            Permissions.Identity.UserPermissionExceptionView, Permissions.Identity.UserPermissionExceptionManage);
        Permissions.ProtectedFromGrant.Should().Contain(Permissions.Identity.UserPermissionExceptionManage);
    }
}