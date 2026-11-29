using Nexora.Application.Common.Models;
using Nexora.Domain.Inventory;

namespace Nexora.Application.Inventory.Abstractions;

public interface IStockItemRepository
{
    /// <summary>
    /// Tracked. Must also find a row that this request created but has not saved yet: a document with two lines for the
    /// same product and warehouse (two batches, say) must reach ONE StockItem, not create two.
    /// </summary>
    Task<StockItem?> GetAsync(Guid productId, Guid warehouseId, CancellationToken ct);

    /// <summary>Is any unit of this product on hand in any warehouse? (a product with stock cannot be deleted)</summary>
    Task<bool> ProductHasStockAsync(Guid productId, CancellationToken ct);

    /// <summary>Is any unit on hand in this warehouse? (a warehouse with stock cannot be deactivated)</summary>
    Task<bool> WarehouseHasStockAsync(Guid warehouseId, CancellationToken ct);

    void Add(StockItem item);
}

/// <summary>Append-only: there is deliberately no Update and no Remove (design 7.4).</summary>
public interface IStockMovementRepository
{
    void Add(StockMovement movement);
}

public interface IStockAdjustmentRepository
{
    void Add(StockAdjustment adjustment);
}

public interface IStockTransferRepository
{
    void Add(StockTransfer transfer);
}

/// <summary>Questions only the ledger can answer: where is this batch, where is this serial?</summary>
public interface IStockLedgerQueries
{
    /// <summary>
    /// Sum of the quantity-changing movements (types 0-3) for the product, optionally narrowed to a warehouse,
    /// a batch and/or a serial number. Counts committed rows only.
    /// </summary>
    Task<int> GetBalanceAsync(Guid productId, Guid? warehouseId, Guid? batchId, Guid? serialNumberId, CancellationToken ct);
}

public sealed record StockLevelFilter(Guid? ProductId, Guid? WarehouseId);

public sealed record MovementFilter(
    Guid? ProductId, Guid? WarehouseId, MovementType? Type, DateTime? FromUtc, DateTime? ToUtc, string? ReferenceType, Guid? ReferenceId);

public interface IStockQueries
{
    Task<PagedList<StockLevelDto>> GetLevelsAsync(PageQuery page, StockLevelFilter filter, CancellationToken ct);
    Task<PagedList<LowStockDto>> GetLowStockAsync(PageQuery page, Guid? warehouseId, CancellationToken ct);
    Task<PagedList<MovementDto>> GetMovementsAsync(PageQuery page, MovementFilter filter, CancellationToken ct);
    Task<StockAdjustmentDto?> GetAdjustmentAsync(Guid id, CancellationToken ct);
    Task<StockTransferDto?> GetTransferAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// One physical or promised change of stock, as another module asks for it. Quantity is SIGNED for adjustments
/// (+ in, - out) and POSITIVE for receipts and reservations.
/// </summary>
public sealed record StockMovementRequest(
    Guid ProductId, Guid WarehouseId, int Quantity, Guid? BatchId, Guid? SerialNumberId, string ReferenceType, Guid ReferenceId);

/// <summary>
/// Inventory's in-process contract for the modules that change stock (design 5.3 and 22.1). Every method only changes
/// TRACKED state: it never saves. The CALLER owns the transaction, so a Goods Receipt can write its own rows and the stock
/// rows in one commit. Callers validate the warehouse once per document; this service validates the product and tracking.
/// </summary>
public interface IStockService
{
    /// <summary>Stock arrives: a Receipt movement (+quantity). Week 5's Goods Receipt calls this inside its own transaction.</summary>
    Task ReceiveAsync(StockMovementRequest request, CancellationToken ct);

    /// <summary>A manual correction: an Adjustment movement, + or -. Used by AdjustStockCommand.</summary>
    Task AdjustAsync(StockMovementRequest request, CancellationToken ct);

    /// <summary>Both legs of a transfer line: a negative Transfer movement at the source and a positive one at the destination.</summary>
    Task TransferAsync(Guid transferId, Guid fromWarehouseId, Guid toWarehouseId, TransferLineInput line, CancellationToken ct);
}

/// <summary>Design 5.3: the one synchronous call Sales makes while confirming an order (Week 7). Never saves.</summary>
public interface IStockReservationService
{
    Task ReserveAsync(Guid productId, Guid warehouseId, int quantity, string referenceType, Guid referenceId, CancellationToken ct);
    Task ReleaseAsync(Guid productId, Guid warehouseId, int quantity, string referenceType, Guid referenceId, CancellationToken ct);
}
