namespace Nexora.Application.Common.Messaging.Integration;

// The PAYLOAD contracts of the Inventory events that leave the process. These records are the public API of the module's
// messages: rename a property and every consumer (and the golden-JSON test) breaks, which is the point.

/// <summary><c>inventory.product.created</c>: design 22.1 "ProductCreated" (consumers: AI feature refresh, reporting).</summary>
public sealed record ProductCreatedPayload(Guid ProductId, string Sku, string Name);

/// <summary><c>inventory.stock.changed</c>: design 22.1 "StockLevelChanged". Carries the NEW balance, so a consumer never has to ask.</summary>
public sealed record StockChangedPayload(Guid ProductId, Guid WarehouseId, int QuantityOnHand, int QuantityReserved);
