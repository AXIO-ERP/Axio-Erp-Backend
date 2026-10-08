using FluentAssertions;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;
using Nexora.Domain.Inventory.Events;

namespace Nexora.Domain.UnitTests.Inventory;

public class WarehouseCodeTests
{
    [Theory]
    [InlineData(" wh-01 ", "WH-01")]
    [InlineData("main", "MAIN")]
    public void Create_trims_and_upper_cases(string raw, string expected) =>
        WarehouseCode.Create(raw).Value.Should().Be(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("WH 01")]
    [InlineData("WH_01!")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")]   // 21 chars
    public void Create_rejects_invalid_values(string? raw)
    {
        var act = () => WarehouseCode.Create(raw);
        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void Equal_values_are_equal() =>
        WarehouseCode.Create("wh-1").Should().Be(WarehouseCode.Create("WH-1"));
}

public class WarehouseTests
{
    private static Warehouse NewWarehouse() => Warehouse.Create(WarehouseCode.Create("WH-01"), "Main Warehouse", null);

    [Fact]
    public void Create_makes_an_active_warehouse_and_raises_WarehouseCreated()
    {
        var w = NewWarehouse();

        w.Id.Should().NotBeEmpty();
        w.IsActive.Should().BeTrue();
        w.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<WarehouseCreated>();
    }

    [Fact]
    public void Create_rejects_blank_name()
    {
        var act = () => Warehouse.Create(WarehouseCode.Create("WH-01"), "  ", null);
        act.Should().Throw<DomainException>().Which.Code.Should().Be("WAREHOUSE_NAME_INVALID");
    }

    [Fact]
    public void Deactivate_twice_throws()
    {
        var w = NewWarehouse();
        w.Deactivate();

        var act = () => w.Deactivate();
        act.Should().Throw<DomainException>().Which.Code.Should().Be("WAREHOUSE_ALREADY_INACTIVE");
    }
}
