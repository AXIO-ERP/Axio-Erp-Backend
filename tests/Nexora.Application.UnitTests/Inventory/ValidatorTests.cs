using FluentAssertions;
using Nexora.Application.Common.Models;
using Nexora.Application.Inventory.Commands;
using Nexora.Application.Inventory.Queries;
using Nexora.Domain.Inventory;

namespace Nexora.Application.UnitTests.Inventory;

/// <summary>The validators answer "is the request well formed?" for every field at once (400). They never touch the database.</summary>
public class InventoryValidatorTests
{
    private static IEnumerable<string> Failing<T>(FluentValidation.IValidator<T> validator, T command) =>
        validator.Validate(command).Errors.Select(e => e.PropertyName).Distinct().ToList();

    private static CreateProductCommand GoodProduct => new("SKU-1", "Drill", 1, null, 10m, 5m, 0, false, false);

    [Fact]
    public void A_well_formed_product_passes() =>
        Failing(new CreateProductCommandValidator(), GoodProduct).Should().BeEmpty();

    [Fact]
    public void Every_bad_product_field_is_reported_at_once()
    {
        var bad = new CreateProductCommand("bad sku!", "", 0, new string('9', 65), -1m, -2m, -3, false, false);

        Failing(new CreateProductCommandValidator(), bad)
            .Should().BeEquivalentTo(["Sku", "Name", "CategoryId", "Barcode", "UnitPrice", "UnitCost", "MinStockLevel"]);
    }

    [Fact]
    public void A_zero_price_is_allowed_because_free_items_exist()
    {
        Failing(new CreateProductCommandValidator(), GoodProduct with { UnitPrice = 0m, UnitCost = 0m }).Should().BeEmpty();
    }

    [Fact]
    public void An_adjustment_needs_lines_and_each_line_must_change_something()
    {
        var validator = new AdjustStockCommandValidator();
        var warehouse = Guid.NewGuid();

        Failing(validator, new AdjustStockCommand(warehouse, "FOUND", [])).Should().Contain("Lines");
        Failing(validator, new AdjustStockCommand(warehouse, "FOUND", [new AdjustmentLineInput(Guid.NewGuid(), 0, null, null)]))
            .Should().Contain("Lines[0].QuantityChange");
        Failing(validator, new AdjustStockCommand(warehouse, "FOUND", [new AdjustmentLineInput(Guid.NewGuid(), -3, null, null)])).Should().BeEmpty();
    }

    [Fact]
    public void A_reason_code_has_no_punctuation()
    {
        var validator = new AdjustStockCommandValidator();
        var line = new AdjustmentLineInput(Guid.NewGuid(), 1, null, null);

        Failing(validator, new AdjustStockCommand(Guid.NewGuid(), "bad;code", [line])).Should().Contain("ReasonCode");
        Failing(validator, new AdjustStockCommand(Guid.NewGuid(), "COUNT_CORRECTION", [line])).Should().BeEmpty();
    }

    [Fact]
    public void An_adjustment_has_at_most_200_lines()
    {
        var lines = Enumerable.Range(0, StockAdjustment.MaxLines + 1).Select(_ => new AdjustmentLineInput(Guid.NewGuid(), 1, null, null)).ToList();

        Failing(new AdjustStockCommandValidator(), new AdjustStockCommand(Guid.NewGuid(), "FOUND", lines)).Should().Contain("Lines.Count");
    }

    [Fact]
    public void A_transfer_needs_two_different_warehouses_and_positive_quantities()
    {
        var validator = new TransferStockCommandValidator();
        var same = Guid.NewGuid();
        var line = new TransferLineInput(Guid.NewGuid(), 1, null, null);

        Failing(validator, new TransferStockCommand(same, same, [line])).Should().Contain("ToWarehouseId");
        Failing(validator, new TransferStockCommand(Guid.NewGuid(), Guid.NewGuid(), [new TransferLineInput(Guid.NewGuid(), 0, null, null)]))
            .Should().Contain("Lines[0].Quantity");
        Failing(validator, new TransferStockCommand(Guid.NewGuid(), Guid.NewGuid(), [line])).Should().BeEmpty();
    }

    [Fact]
    public void Serial_registration_needs_values_and_is_capped_per_request()
    {
        var validator = new RegisterSerialsCommandValidator();

        Failing(validator, new RegisterSerialsCommand(Guid.NewGuid(), [])).Should().Contain("SerialValues");
        Failing(validator, new RegisterSerialsCommand(Guid.NewGuid(), Enumerable.Range(0, 501).Select(i => $"SN-{i}").ToList()))
            .Should().Contain("SerialValues.Count");
    }

    [Theory]
    [InlineData("name")]
    [InlineData("-price")]
    [InlineData("createdAt")]
    [InlineData(null)]
    public void Product_lists_accept_only_whitelisted_sorts(string? sort) =>
        Failing(new ListProductsQueryValidator(), new ListProductsQuery(new PageQuery(Sort: sort), null, null)).Should().BeEmpty();

    [Theory]
    [InlineData("Name; DROP TABLE Products")]
    [InlineData("unitCost")]
    [InlineData("price desc")]
    public void Anything_else_is_a_400_so_a_client_can_never_name_a_column(string sort) =>
        Failing(new ListProductsQueryValidator(), new ListProductsQuery(new PageQuery(Sort: sort), null, null)).Should().Contain("Page.Sort");

    [Fact]
    public void The_movement_ledger_sorts_only_by_time_and_needs_an_ordered_date_range()
    {
        var validator = new ListMovementsQueryValidator();
        var now = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

        Failing(validator, new ListMovementsQuery(new PageQuery(Sort: "quantity"), null, null, null, null, null, null, null)).Should().Contain("Page.Sort");
        Failing(validator, new ListMovementsQuery(new PageQuery(), null, null, null, now, now.AddDays(-1), null, null)).Should().Contain("");
        Failing(validator, new ListMovementsQuery(new PageQuery(Sort: "-occurredAt"), null, null, null, now.AddDays(-1), now, null, null)).Should().BeEmpty();
    }

    [Fact]
    public void Stock_levels_sort_by_sku_on_hand_or_sellable()
    {
        var validator = new GetStockLevelsQueryValidator();

        Failing(validator, new GetStockLevelsQuery(new PageQuery(Sort: "-sellable"), null, null)).Should().BeEmpty();
        Failing(validator, new GetStockLevelsQuery(new PageQuery(Sort: "reserved"), null, null)).Should().Contain("Page.Sort");
    }
}
