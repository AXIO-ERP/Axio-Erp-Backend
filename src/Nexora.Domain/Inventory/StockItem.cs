using Nexora.Domain.Common;
using Nexora.Domain.Inventory.Events;

namespace Nexora.Domain.Inventory;

/// <summary>
/// The CURRENT balance of one product in one warehouse (design 6.3). It is a denormalised cache of the ledger: after any
/// sequence of operations, QuantityOnHand equals the sum of the quantity-changing StockMovements for the same pair.
/// The aggregate protects two numbers and one rule:
///   QuantityOnHand  : physically there.            never below 0
///   QuantityReserved: promised to confirmed orders. never above QuantityOnHand
///   Sellable = OnHand - Reserved: the only number a salesperson may promise (design 7.2).
/// RowVersion is the optimistic-concurrency token: two requests that load the same row cannot both write it.
/// </summary>
public sealed class StockItem : AggregateRoot<Guid>
{
    private StockItem() { }                                       // EF Core only

    private StockItem(Guid id, Guid productId, Guid warehouseId) : base(id)
    {
        ProductId = productId;
        WarehouseId = warehouseId;
    }

    public Guid ProductId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public int QuantityOnHand { get; private set; }
    public int QuantityReserved { get; private set; }

    /// <summary>The one persistence-flavoured property a domain entity carries (SQL Server rowversion).</summary>
    public byte[] RowVersion { get; private set; } = [];

    public int Sellable => QuantityOnHand - QuantityReserved;

    /// <summary>Design 7.1: rows are created lazily, the first time stock is received or adjusted for a product in a warehouse.</summary>
    public static StockItem Create(Guid productId, Guid warehouseId)
    {
        if (productId == Guid.Empty || warehouseId == Guid.Empty)
            throw new DomainException("STOCK_ITEM_INVALID", "A stock item needs a product and a warehouse.");

        return new StockItem(SequentialGuid.New(), productId, warehouseId);
    }

    /// <summary>Stock arrives (receipt, positive adjustment, transfer in).</summary>
    public void Add(Quantity quantity)
    {
        if ((long)QuantityOnHand + quantity.Value > int.MaxValue)
            throw new DomainException("STOCK_OVERFLOW", "The resulting quantity is too large.");

        QuantityOnHand += quantity.Value;
        Changed();
    }

    /// <summary>
    /// Stock leaves for a reason other than a sale (negative adjustment, transfer out). It may only take what is SELLABLE:
    /// stock promised to a confirmed order stays put, otherwise Reserved would exceed OnHand (a DB CHECK, design 7.4).
    /// </summary>
    public void Remove(Quantity quantity)
    {
        EnsureSellable(quantity);
        QuantityOnHand -= quantity.Value;
        Changed();
    }

    /// <summary>A confirmed sales order promises units. OnHand does not move: nothing has left the building.</summary>
    public void Reserve(Quantity quantity)
    {
        EnsureSellable(quantity);
        QuantityReserved += quantity.Value;
        Changed();
    }

    public void ReleaseReservation(Quantity quantity)
    {
        if (quantity.Value > QuantityReserved)
            throw new DomainException("RESERVATION_EXCEEDS_RESERVED",
                $"Cannot release {quantity.Value}: only {QuantityReserved} are reserved.");

        QuantityReserved -= quantity.Value;
        Changed();
    }

    private void EnsureSellable(Quantity quantity)
    {
        if (quantity.Value > Sellable)
            throw new DomainException("INSUFFICIENT_STOCK", $"Requested {quantity.Value}, only {Sellable} available.");
    }

    private void Changed() => Raise(new StockLevelChanged(ProductId, WarehouseId, QuantityOnHand, QuantityReserved));
}
