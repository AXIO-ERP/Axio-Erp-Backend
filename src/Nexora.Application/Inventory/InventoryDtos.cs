using Nexora.Domain.Inventory;

namespace Nexora.Application.Inventory;

// ── Catalogue ─────────────────────────────────────────────────────────────────────────────────────
public sealed record CategoryDto(int Id, string Name, int? ParentCategoryId)
{
    public static CategoryDto From(Category c) => new(c.Id, c.Name, c.ParentCategoryId);
}

public sealed record ProductDto(
    Guid Id, string Sku, string Name, int CategoryId, string? Barcode,
    decimal UnitPrice, decimal UnitCost, string CurrencyCode, int MinStockLevel,
    bool TracksBatches, bool TracksSerials, bool IsActive)
{
    public static ProductDto From(Product p) => new(
        p.Id, p.Sku.Value, p.Name, p.CategoryId, p.Barcode?.Value,
        p.UnitPrice.Amount, p.UnitCost.Amount, p.CurrencyCode, p.MinStockLevel,
        p.TracksBatches, p.TracksSerials, p.IsActive);
}

public sealed record BatchDto(Guid Id, Guid ProductId, string BatchNumber, DateOnly? ExpirationDate, DateOnly ReceivedDate)
{
    public static BatchDto From(Batch b) => new(b.Id, b.ProductId, b.BatchNumber, b.ExpirationDate, b.ReceivedDate);
}

public sealed record SerialNumberDto(Guid Id, Guid ProductId, string SerialValue, string Status)
{
    public static SerialNumberDto From(SerialNumber s) => new(s.Id, s.ProductId, s.SerialValue, s.Status.ToString());
}

// ── Stock ─────────────────────────────────────────────────────────────────────────────────────────
/// <summary>One product in one warehouse. Sellable = OnHand - Reserved is the number Sales may promise (design 7.2).</summary>
public sealed record StockLevelDto(
    Guid ProductId, string Sku, string ProductName, Guid WarehouseId, string WarehouseCode,
    int QuantityOnHand, int QuantityReserved, int QuantitySellable);

/// <summary>A product whose sellable stock, summed over the chosen warehouses, is at or below its minimum level.</summary>
public sealed record LowStockDto(
    Guid ProductId, string Sku, string ProductName, int MinStockLevel,
    int QuantityOnHand, int QuantityReserved, int QuantitySellable);

public sealed record MovementDto(
    Guid Id, Guid ProductId, Guid WarehouseId, string MovementType, int Quantity,
    Guid? BatchId, Guid? SerialNumberId, string ReferenceType, Guid ReferenceId, DateTime OccurredAtUtc);

public sealed record AdjustmentLineDto(Guid ProductId, int QuantityChange, Guid? BatchId, Guid? SerialNumberId);

public sealed record StockAdjustmentDto(
    Guid Id, Guid WarehouseId, string ReasonCode, Guid AdjustedByUserId, DateTime CreatedAtUtc,
    IReadOnlyList<AdjustmentLineDto> Lines)
{
    public static StockAdjustmentDto From(StockAdjustment a) => new(a.Id, a.WarehouseId, a.ReasonCode, a.AdjustedByUserId, a.CreatedAtUtc,
        a.Lines.Select(l => new AdjustmentLineDto(l.ProductId, l.QuantityChange, l.BatchId, l.SerialNumberId)).ToList());
}

public sealed record TransferLineDto(Guid ProductId, int Quantity, Guid? BatchId, Guid? SerialNumberId);

public sealed record StockTransferDto(
    Guid Id, Guid FromWarehouseId, Guid ToWarehouseId, string Status, DateTime RequestedAtUtc, DateTime? CompletedAtUtc,
    Guid CreatedByUserId, IReadOnlyList<TransferLineDto> Lines)
{
    public static StockTransferDto From(StockTransfer t) => new(t.Id, t.FromWarehouseId, t.ToWarehouseId, t.Status.ToString(),
        t.RequestedAtUtc, t.CompletedAtUtc, t.CreatedByUserId,
        t.Lines.Select(l => new TransferLineDto(l.ProductId, l.Quantity, l.BatchId, l.SerialNumberId)).ToList());
}
