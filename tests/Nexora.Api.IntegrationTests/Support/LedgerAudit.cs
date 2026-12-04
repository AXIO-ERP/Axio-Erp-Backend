using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Domain.Inventory;
using Nexora.Infrastructure.Persistence.Inventory;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// The one rule that makes the ledger trustworthy (design 7.4, schema v2): for EVERY product in EVERY warehouse,
/// QuantityOnHand equals the sum of the physical movements (types 0-3) and QuantityReserved equals the sum of the
/// reservation movements (types 4-5). Reads the database directly, because the API deliberately has no "recount" endpoint.
/// Works over every row the whole test run has produced, so a bug in ANY test's data shows up in any test that calls it.
/// </summary>
public static class LedgerAudit
{
    public static async Task AssertConsistentAsync(NexoraApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();

        var items = await db.StockItems.AsNoTracking()
            .Select(s => new { s.ProductId, s.WarehouseId, s.QuantityOnHand, s.QuantityReserved })
            .ToListAsync();

        var ledger = await db.StockMovements.AsNoTracking()
            .GroupBy(m => new { m.ProductId, m.WarehouseId })
            .Select(g => new
            {
                g.Key.ProductId,
                g.Key.WarehouseId,
                OnHand = g.Sum(m => m.MovementType <= MovementType.Adjustment ? m.Quantity : 0),
                Reserved = g.Sum(m => m.MovementType >= MovementType.Reservation ? m.Quantity : 0)
            })
            .ToListAsync();

        var itemByKey = items.ToDictionary(i => (i.ProductId, i.WarehouseId));
        var mismatches = new List<string>();

        foreach (var row in ledger)
        {
            itemByKey.TryGetValue((row.ProductId, row.WarehouseId), out var item);
            var onHand = item?.QuantityOnHand ?? 0;
            var reserved = item?.QuantityReserved ?? 0;
            if (onHand != row.OnHand || reserved != row.Reserved)
                mismatches.Add($"product {row.ProductId} / warehouse {row.WarehouseId}: stock row says {onHand}/{reserved}, ledger says {row.OnHand}/{row.Reserved}");
        }

        var ledgerKeys = ledger.Select(l => (l.ProductId, l.WarehouseId)).ToHashSet();
        mismatches.AddRange(items.Where(i => !ledgerKeys.Contains((i.ProductId, i.WarehouseId)) && (i.QuantityOnHand != 0 || i.QuantityReserved != 0))
            .Select(i => $"product {i.ProductId} / warehouse {i.WarehouseId}: stock row says {i.QuantityOnHand}/{i.QuantityReserved} but the ledger has NO movements"));

        mismatches.Should().BeEmpty("QuantityOnHand/QuantityReserved must always equal what the append-only ledger adds up to");
        items.Should().OnlyContain(i => i.QuantityOnHand >= 0 && i.QuantityReserved >= 0 && i.QuantityReserved <= i.QuantityOnHand,
            "the database CHECK constraints and the domain guards say stock is never negative and never over-reserved");
    }
}