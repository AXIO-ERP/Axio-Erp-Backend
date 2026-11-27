using FluentAssertions;
using Nexora.Domain.Common;
using Nexora.Domain.Identity;

namespace Nexora.Domain.UnitTests.Identity;

public class PermissionTests
{
    [Fact]
    public void Create_trims_and_accepts_three_or_four_segments()
    {
        Permission.Create(" inventory.product.read ").Code.Should().Be("inventory.product.read");
        Permission.Create("hr.leave.approve.hr").Code.Should().Be("hr.leave.approve.hr");
    }

    [Theory]
    [InlineData("inventory.read")]              // two segments
    [InlineData("Inventory.product.read")]      // upper-case start
    [InlineData("inventory.product.read2")]     // digit
    [InlineData("  ")]
    public void Malformed_codes_are_rejected(string code) =>
        FluentActions.Invoking(() => Permission.Create(code)).Should().Throw<DomainException>();
}

public class RoleTests
{
    [Fact]
    public void Name_is_trimmed_and_custom_roles_are_not_built_in()
    {
        var role = Role.Create("  Auditor ");

        role.Name.Should().Be("Auditor");
        role.IsBuiltIn.Should().BeFalse();
    }

    [Fact]
    public void SetPermissions_changes_only_the_rows_that_differ()
    {
        var role = Role.Create("Auditor");
        role.SetPermissions([1, 2, 3]);
        var untouched = role.Permissions.First(p => p.PermissionId == 2);

        role.SetPermissions([2, 4]);

        role.Permissions.Select(p => p.PermissionId).Should().BeEquivalentTo([2, 4]);
        role.Permissions.First(p => p.PermissionId == 2).Should().BeSameAs(untouched);   // keeps the audit trail clean
    }

    [Fact]
    public void A_custom_role_can_be_emptied_and_deleted()
    {
        var role = Role.Create("Auditor");
        role.SetPermissions([1]);

        role.SetPermissions([]);

        role.Permissions.Should().BeEmpty();
        FluentActions.Invoking(role.EnsureCanBeDeleted).Should().NotThrow();
        FluentActions.Invoking(role.EnsureCanBeModified).Should().NotThrow();
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("admin")]
    [InlineData("Manager")]
    public void Built_in_roles_can_neither_be_changed_nor_deleted(string name)
    {
        var role = Role.Create(name);

        FluentActions.Invoking(role.EnsureCanBeDeleted).Should().Throw<DomainException>().Which.Code.Should().Be("ROLE_BUILT_IN");
        FluentActions.Invoking(role.EnsureCanBeModified).Should().Throw<DomainException>().Which.Code.Should().Be("ROLE_BUILT_IN");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void A_blank_name_is_rejected(string? name) =>
        FluentActions.Invoking(() => Role.Create(name)).Should().Throw<DomainException>();
}

public class UserAccessRulesTests
{
    [Fact]
    public void A_user_must_have_at_least_one_role()
    {
        FluentActions.Invoking(() => UserAccessRules.EnsureHasRole([])).Should().Throw<DomainException>().Which.Code.Should().Be("USER_REQUIRES_ROLE");
        FluentActions.Invoking(() => UserAccessRules.EnsureHasRole([1])).Should().NotThrow();
    }

    [Fact]
    public void Scopes_are_normalised_to_their_canonical_spelling_and_deduplicated() =>
        UserAccessRules.NormalizeScopes(["sales", "SALES", " Warehouse "]).Should().Equal("Sales", "Warehouse");

    [Fact]
    public void An_unknown_scope_is_rejected() =>
        FluentActions.Invoking(() => UserAccessRules.NormalizeScopes(["Marketing"])).Should().Throw<DomainException>().Which.Code.Should().Be("SCOPE_INVALID");
}
