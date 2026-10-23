using FluentAssertions;
using Nexora.Domain.Common;
using Nexora.Domain.Identity;
using Nexora.Domain.Identity.Events;

namespace Nexora.Domain.UnitTests.Identity;

public class AccessModelTests
{
    [Fact]
    public void Permission_Create_throws_on_empty_code()
    {
        Assert.Throws<DomainException>(() =>
            Permission.Create(null));
        Assert.Throws<DomainException>(() =>
            Permission.Create(""));
        Assert.Throws<DomainException>(() =>
            Permission.Create("   "));
    }

    [Fact]
    public void Permission_Create_throws_on_too_long_code()
    {
        var tooLong = new string('a', Permission.CodeMaxLength + 1);
        Assert.Throws<DomainException>(() =>
            Permission.Create(tooLong));
    }

    [Fact]
    public void Permission_Create_throws_on_bad_format()
    {
        Assert.Throws<DomainException>(() =>
            Permission.Create("invalid")); // no dots
        Assert.Throws<DomainException>(() =>
            Permission.Create("inventory")); // one segment
        Assert.Throws<DomainException>(() =>
            Permission.Create("inventory.product")); // two segments
        Assert.Throws<DomainException>(() =>
            Permission.Create("Inventory.Product.Read")); // uppercase start
        Assert.Throws<DomainException>(() =>
            Permission.Create("inventory.product.read_")); // underscore
        Assert.Throws<DomainException>(() =>
            Permission.Create("inventory.product.read2")); // digit
    }

    [Fact]
    public void Permission_Create_succeeds_on_good_format()
    {
        var p = Permission.Create("inventory.warehouse.read");
        p.Should().NotBeNull();
        p.Code.Should().Be("inventory.warehouse.read");
    }

    [Fact]
    public void Role_Create_throws_on_empty_name()
    {
        Assert.Throws<DomainException>(() =>
            Role.Create(null));
        Assert.Throws<DomainException>(() =>
            Role.Create(""));
        Assert.Throws<DomainException>(() =>
            Role.Create("   "));
    }

    [Fact]
    public void Role_Create_throws_on_too_long_name()
    {
        var tooLong = new string('a', Role.NameMaxLength + 1);
        Assert.Throws<DomainException>(() =>
            Role.Create(tooLong));
    }

    [Fact]
    public void Role_Create_succeeds_on_good_name()
    {
        var r = Role.Create("Admin");
        r.Should().NotBeNull();
        r.Name.Should().Be("Admin");
    }

    [Fact]
    public void Role_SetPermissions_updates_cleanly()
    {
        var role = Role.Create("Test");
        var perm1 = Permission.Create("one.two.three");
        var perm2 = Permission.Create("four.five.six");

        role.SetPermissions(new[] { perm1.Id, perm2.Id });
        role.Permissions.Should().HaveCount(2);
        role.Permissions.Should().Contain(p => p.PermissionId == perm1.Id);
        role.Permissions.Should().Contain(p => p.PermissionId == perm2.Id);

        // change to only perm2
        role.SetPermissions(new[] { perm2.Id });
        role.Permissions.Should().HaveCount(1);
        role.Permissions.Should().Contain(p => p.PermissionId == perm2.Id);

        // change to empty
        role.SetPermissions(Array.Empty<int>());
        role.Permissions.Should().BeEmpty();
    }

    [Fact]
    public void Role_EnsureCanBeModified_throws_on_builtin()
    {
        var role = Role.Create(Nexora.Domain.Identity.Permissions.RoleNames.Admin);
        Assert.Throws<DomainException>(() =>
            role.EnsureCanBeModified());
    }

    [Fact]
    public void Role_EnsureCanBeModified_does_not_throw_on_custom()
    {
        var role = Role.Create("CustomRole");
        role.EnsureCanBeModified(); // should not throw
    }

    [Fact]
    public void UserAccessRules_EnsureHasRole_throws_on_empty()
    {
        Assert.Throws<DomainException>(() =>
            UserAccessRules.EnsureHasRole(Array.Empty<int>()));
    }

    [Fact]
    public void UserAccessRules_EnsureHasRole_does_not_throw_on_nonempty()
    {
        UserAccessRules.EnsureHasRole(new[] { 1 }); // should not throw
    }

    [Fact]
    public void UserAccessRules_NormalizeScopes_returns_correct_casing()
    {
        var result = UserAccessRules.NormalizeScopes(new[] { "warehouse", "WAREHOUSE", "Warehouse" });
        result.Should().HaveCount(1);
        result.First().Should().Be("Warehouse");
    }

    [Fact]
    public void UserAccessRules_NormalizeScopes_throws_on_unknown()
    {
        Assert.Throws<DomainException>(() =>
            UserAccessRules.NormalizeScopes(new[] { "unknown" }));
    }

    [Fact]
    public void UserEvents_have_correct_structure()
    {
        var userId = Guid.NewGuid();
        var email = "test@example.com";
        var ev = new UserCreated(userId, email);
        ev.UserId.Should().Be(userId);
        ev.Email.Should().Be(email);

        var roleIds = new[] { 1, 2, 3 };
        var ev2 = new UserRoleChanged(userId, roleIds);
        ev2.UserId.Should().Be(userId);
        ev2.RoleIds.Should().BeEquivalentTo(roleIds);
    }
}