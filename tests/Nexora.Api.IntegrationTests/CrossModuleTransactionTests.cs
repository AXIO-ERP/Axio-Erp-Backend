using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure.Persistence.Inventory;
using Nexora.Infrastructure.Persistence.Purchasing;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// The smallest real-database proof of <see cref="ICrossModuleTransaction"/>, using only tables that exist since Week 4 (Suppliers in
/// Purchasing, Warehouses and Products in Inventory), so it can run before any Week 5 persistence exists. It goes straight to the port,
/// with no HTTP in between: what one request would get from the container, minus the controller.
/// If one of the EF assumptions behind the transaction is wrong (Volume 4L, step 4.2), THIS is the class that fails first, and its
/// failure message names the assumption.
/// </summary>
[Collection("api")]
public sealed class CrossModuleTransactionTests(NexoraApiFactory factory)
{
    private static Supplier NewSupplier() => Supplier.Create(StockDesk.Unique("Smoke supplier "), null, null, DateTime.UtcNow, null);
    private static Warehouse NewWarehouse() => Warehouse.Create(WarehouseCode.Create(StockDesk.Unique("S", 9)), "Smoke warehouse", null);

    private static Product NewProduct(string sku, int categoryId) =>
        Product.Create(Sku.Create(sku), "Smoke product", categoryId, null, Money.Create(1m), Money.Create(1m), 0, false, false, DateTime.UtcNow, null);

    private Task<bool> SupplierExistsAsync(Guid id) =>
        factory.InScopeAsync(async sp => await sp.GetRequiredService<PurchasingDbContext>().Suppliers.AsNoTracking().AnyAsync(s => s.Id == id));

    private Task<bool> WarehouseExistsAsync(Guid id) =>
        factory.InScopeAsync(async sp => await sp.GetRequiredService<InventoryDbContext>().Warehouses.AsNoTracking().AnyAsync(w => w.Id == id));

    [Fact]
    public async Task Rows_of_two_modules_saved_in_one_transaction_are_both_there_afterwards()
    {
        var (supplier, warehouse) = (NewSupplier(), NewWarehouse());

        await factory.InScopeAsync(async sp =>
        {
            var (purchasing, inventory) = (sp.GetRequiredService<PurchasingDbContext>(), sp.GetRequiredService<InventoryDbContext>());
            return await sp.GetRequiredService<ICrossModuleTransaction>().RunAsync(_ =>
            {
                purchasing.Suppliers.Add(supplier);
                inventory.Warehouses.Add(warehouse);
                return Task.FromResult(0);
            }, default);
        });

        (await SupplierExistsAsync(supplier.Id)).Should().BeTrue();
        (await WarehouseExistsAsync(warehouse.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task When_the_second_module_cannot_save_the_first_modules_row_is_taken_back_too()
    {
        // Purchasing saves FIRST (registration order). Inventory then hits the unique SKU index. Without ONE transaction the supplier would stay.
        using var stock = await StockDesk.OpenAsync(factory);
        var categoryId = await stock.DefaultCategoryAsync();
        var sku = StockDesk.Unique("DUP-", 8);
        var (supplier, first, second) = (NewSupplier(), NewProduct(sku, categoryId), NewProduct(sku, categoryId));

        var act = () => factory.InScopeAsync(async sp =>
        {
            var (purchasing, inventory) = (sp.GetRequiredService<PurchasingDbContext>(), sp.GetRequiredService<InventoryDbContext>());
            return await sp.GetRequiredService<ICrossModuleTransaction>().RunAsync(_ =>
            {
                purchasing.Suppliers.Add(supplier);
                inventory.Products.Add(first);
                inventory.Products.Add(second);
                return Task.FromResult(0);
            }, default);
        });

        (await act.Should().ThrowAsync<ConflictException>("the module's own save pipeline translates the SQL error, and the transaction lets it through unchanged"))
            .Which.Code.Should().Be("UNIQUE_VIOLATION");

        (await SupplierExistsAsync(supplier.Id)).Should().BeFalse("it was saved inside the transaction and must have been rolled back with it");
        (await factory.InScopeAsync(async sp => await sp.GetRequiredService<InventoryDbContext>().Products.AsNoTracking().AnyAsync(p => p.Id == first.Id)))
            .Should().BeFalse();
    }

    [Fact]
    public async Task An_error_in_the_work_itself_rolls_everything_back_and_arrives_unchanged()
    {
        var (supplier, warehouse) = (NewSupplier(), NewWarehouse());
        var rule = new DomainException("SMOKE_RULE", "A business rule said no.");

        var act = () => factory.InScopeAsync(async sp =>
        {
            var (purchasing, inventory) = (sp.GetRequiredService<PurchasingDbContext>(), sp.GetRequiredService<InventoryDbContext>());
            return await sp.GetRequiredService<ICrossModuleTransaction>().RunAsync<int>(_ =>
            {
                purchasing.Suppliers.Add(supplier);
                inventory.Warehouses.Add(warehouse);
                throw rule;
            }, default);
        });

        (await act.Should().ThrowAsync<DomainException>()).Which.Should().BeSameAs(rule);
        (await SupplierExistsAsync(supplier.Id)).Should().BeFalse();
        (await WarehouseExistsAsync(warehouse.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task The_two_module_contexts_share_one_connection_inside_a_scope_and_never_across_scopes()
    {
        var (sameInScope, other) = await factory.InScopeAsync(async sp =>
        {
            var (purchasing, inventory) = (sp.GetRequiredService<PurchasingDbContext>(), sp.GetRequiredService<InventoryDbContext>());
            var shared = ReferenceEquals(purchasing.Database.GetDbConnection(), inventory.Database.GetDbConnection());
            var elsewhere = await factory.InScopeAsync(inner => Task.FromResult(inner.GetRequiredService<PurchasingDbContext>().Database.GetDbConnection()));
            return (shared, ReferenceEquals(elsewhere, purchasing.Database.GetDbConnection()));
        });

        sameInScope.Should().BeTrue("a SQL transaction belongs to ONE connection");
        other.Should().BeFalse("two requests must never share a connection");
    }
}