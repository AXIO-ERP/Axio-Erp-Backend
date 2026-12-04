namespace Nexora.Api.Contracts.Inventory;

/// <summary>One line of a stock adjustment. QuantityChange is signed: +5 adds five units, -3 removes three. Never 0.</summary>
public sealed record AdjustmentLineRequest(Guid ProductId, int QuantityChange, Guid? BatchId, Guid? SerialNumberId);

public sealed record AdjustStockRequest(Guid WarehouseId, string ReasonCode, IReadOnlyList<AdjustmentLineRequest>? Lines);

/// <summary>One line of a transfer. Quantity is positive: the direction is the document's From → To.</summary>
public sealed record TransferLineRequest(Guid ProductId, int Quantity, Guid? BatchId, Guid? SerialNumberId);

public sealed record TransferStockRequest(Guid FromWarehouseId, Guid ToWarehouseId, IReadOnlyList<TransferLineRequest>? Lines);
