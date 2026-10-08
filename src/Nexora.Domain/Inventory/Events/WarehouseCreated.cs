using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory.Events;

public sealed record WarehouseCreated(Guid WarehouseId, string Code, string Name) : DomainEvent;
