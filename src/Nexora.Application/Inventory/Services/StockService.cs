using Nexora.Application.Common.Exceptions;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Common;
using Nexora.Domain.Inventory;

namespace Nexora.Application.Inventory.Services;

/// <summary>
/// The one place that turns "N units moved" into the three things that must always change together (design 7.4):
/// the StockItem balance, the ledger row, and the tracking checks. It changes tracked state only and never saves,
/// so whoever calls it decides what else commits in the same transaction.
/// </summary>
public sealed class StockService(
    IProductRepository products, IBatchRepository batches, ISerialNumberRepository serials,
    IStockItemRepository items, IStockMovementRepository movements, IStockLedgerQueries ledger, TimeProvider clock)
    : IStockService, IStockReservationService
{
    // ── IStockService ─────────────────────────────────────────────────────────────────────────────

    public async Task ReceiveAsync(StockMovementRequest r, CancellationToken ct)
    {
        var product = await RequireProductAsync(r.ProductId, ct);
        await CheckReferencesAsync(product, r.BatchId, r.SerialNumberId, r.Quantity, ct);
        await StockInAsync(product, r.WarehouseId, r.Quantity, r.BatchId, r.SerialNumberId,
            MovementType.Receipt, r.ReferenceType, r.ReferenceId, requireNewSerial: true, ct);
    }

    public async Task AdjustAsync(StockMovementRequest r, CancellationToken ct)
    {
        var product = await RequireProductAsync(r.ProductId, ct);
        await CheckReferencesAsync(product, r.BatchId, r.SerialNumberId, r.Quantity, ct);

        if (r.Quantity > 0)
            await StockInAsync(product, r.WarehouseId, r.Quantity, r.BatchId, r.SerialNumberId,
                MovementType.Adjustment, r.ReferenceType, r.ReferenceId, requireNewSerial: true, ct);
        else
            await StockOutAsync(product, r.WarehouseId, -r.Quantity, r.BatchId, r.SerialNumberId,
                MovementType.Adjustment, r.ReferenceType, r.ReferenceId, ct);
    }

    public async Task TransferAsync(Guid transferId, Guid fromWarehouseId, Guid toWarehouseId, TransferLineInput line, CancellationToken ct)
    {
        var product = await RequireProductAsync(line.ProductId, ct);
        await CheckReferencesAsync(product, line.BatchId, line.SerialNumberId, line.Quantity, ct);

        // The two legs of design 7.5. They are only tracked changes here: the handler's single SaveChanges commits both or neither.
        await StockOutAsync(product, fromWarehouseId, line.Quantity, line.BatchId, line.SerialNumberId,
            MovementType.Transfer, "StockTransfer", transferId, ct);

        // requireNewSerial is false: the serial is still "in stock" in the source warehouse until the commit, and that is expected.
        await StockInAsync(product, toWarehouseId, line.Quantity, line.BatchId, line.SerialNumberId,
            MovementType.Transfer, "StockTransfer", transferId, requireNewSerial: false, ct);
    }

    // ── IStockReservationService ─────────────────────────────────────────────────────────────────

    public async Task ReserveAsync(Guid productId, Guid warehouseId, int quantity, string referenceType, Guid referenceId, CancellationToken ct)
    {
        var product = await RequireProductAsync(productId, ct);
        if (!product.IsActive)
            throw new DomainException("PRODUCT_NOT_SELLABLE", "An inactive product cannot be reserved.");

        var amount = Quantity.Create(quantity);
        var item = await items.GetAsync(productId, warehouseId, ct);
        var available = item?.Sellable ?? 0;
        if (item is null || available < quantity)
            throw new InsufficientStockException(productId, warehouseId, quantity, available);

        item.Reserve(amount);                                    // OnHand does not move (design 7.3)

        // 🟧 Design 7.4 asks for a batch/serial on every movement. Sales lines carry neither in Schema v2, so the
        // rule is enforced on PHYSICAL movements (types 0-3); a reservation is a promise about a product, not about a lot.
        movements.Add(StockMovement.Create(MovementType.Reservation, productId, warehouseId, quantity, null, null,
            referenceType, referenceId, Now()));
    }

    public async Task ReleaseAsync(Guid productId, Guid warehouseId, int quantity, string referenceType, Guid referenceId, CancellationToken ct)
    {
        // No product check on purpose: a cancelled order must be able to give its promise back even after the product was discontinued.
        var amount = Quantity.Create(quantity);
        var item = await items.GetAsync(productId, warehouseId, ct)
                   ?? throw new DomainException("RESERVATION_EXCEEDS_RESERVED", $"Cannot release {quantity}: nothing is reserved.");

        item.ReleaseReservation(amount);
        movements.Add(StockMovement.Create(MovementType.ReservationRelease, productId, warehouseId, -quantity, null, null,
            referenceType, referenceId, Now()));
    }

    // ── The two primitives ───────────────────────────────────────────────────────────────────────

    private async Task StockInAsync(Product product, Guid warehouseId, int amount, Guid? batchId, Guid? serialId,
        MovementType type, string referenceType, Guid referenceId, bool requireNewSerial, CancellationToken ct)
    {
        var quantity = Quantity.Create(amount);

        if (serialId is not null && requireNewSerial)
        {
            // A physical unit cannot arrive twice: if the ledger says it is already somewhere, something is wrong with the document.
            var balance = await ledger.GetBalanceAsync(product.Id, null, null, serialId, ct);
            if (balance != 0)
                throw new ConflictException("SERIAL_ALREADY_IN_STOCK", "That serial number is already in stock.");
        }

        var item = await items.GetAsync(product.Id, warehouseId, ct);
        if (item is null)
        {
            item = StockItem.Create(product.Id, warehouseId);   // design 7.1: created lazily, on the first stock in
            items.Add(item);
        }

        item.Add(quantity);
        movements.Add(StockMovement.Create(type, product.Id, warehouseId, amount, batchId, serialId, referenceType, referenceId, Now()));
    }

    private async Task StockOutAsync(Product product, Guid warehouseId, int amount, Guid? batchId,
    Guid? serialId, MovementType type, string referenceType, Guid referenceId, CancellationToken ct)
    {
        var quantity = Quantity.Create(amount);

        // First: check the exact serial location.
        if (serialId is not null)
        {
            var serialBalance = await ledger.GetBalanceAsync(
                product.Id, warehouseId, null, serialId, ct);

            if (serialBalance < 1)
                throw new ConflictException(
                    "SERIAL_NOT_IN_WAREHOUSE",
                    "That serial number is not in this warehouse.");
        }

        // Second: check the total available stock.
        var item = await items.GetAsync(product.Id, warehouseId, ct);
        var available = item?.Sellable ?? 0;

        if (item is null || available < amount)
            throw new InsufficientStockException(product.Id, warehouseId, amount, available);

        // Third: check the exact batch quantity.
        if (serialId is null && batchId is not null)
        {
            var inBatch = await ledger.GetBalanceAsync(
                product.Id, warehouseId, batchId, null, ct);

            if (inBatch < amount)
                throw new ConflictException(
                    "BATCH_QUANTITY_INSUFFICIENT",
                    $"The batch has {inBatch} in this warehouse; {amount} requested.");
        }

        item.Remove(quantity);

        movements.Add(StockMovement.Create(
            type, product.Id, warehouseId, -amount,
            batchId, serialId, referenceType, referenceId, Now()));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    private async Task<Product> RequireProductAsync(Guid productId, CancellationToken ct) =>
        await products.GetByIdAsync(productId, ct) ?? throw new NotFoundException("Product", productId);

    /// <summary>Design 7.4 (tracking rules) plus: the batch and the serial must exist AND belong to this product.</summary>
    private async Task CheckReferencesAsync(Product product, Guid? batchId, Guid? serialId, int quantity, CancellationToken ct)
    {
        product.EnsureTrackingReferences(batchId, serialId, quantity);

        if (batchId is { } b)
        {
            var batch = await batches.GetByIdAsync(b, ct);
            if (batch is null || batch.ProductId != product.Id) throw new NotFoundException("Batch", b);
        }

        if (serialId is { } s)
        {
            var serial = await serials.GetByIdAsync(s, ct);
            if (serial is null || serial.ProductId != product.Id) throw new NotFoundException("Serial number", s);
        }
    }

    private DateTime Now() => clock.GetUtcNow().UtcDateTime;
}
