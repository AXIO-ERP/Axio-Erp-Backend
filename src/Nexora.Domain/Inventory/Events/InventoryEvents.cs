using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory.Events;

/// <summary>Design 22.1: a product was added to the catalogue. Consumers (AI feature refresh, reporting) arrive in later weeks.</summary>
public sealed record ProductCreated(Guid ProductId, string Sku, string Name) : DomainEvent;

/// <summary>Design 22.1: informational and high-frequency. Carries the NEW balance, so a consumer never has to ask.</summary>
public sealed record StockLevelChanged(Guid ProductId, Guid WarehouseId, int QuantityOnHand, int QuantityReserved) : DomainEvent;

public sealed record TransferredLine(Guid ProductId, int Quantity, Guid? BatchId, Guid? SerialNumberId);

/// <summary>Design 22.1: both legs of a transfer are done. Raised once, after the whole transfer succeeded.</summary>
public sealed record StockTransferCompleted(Guid TransferId, Guid FromWarehouseId, Guid ToWarehouseId, IReadOnlyList<TransferredLine> Lines) : DomainEvent;
