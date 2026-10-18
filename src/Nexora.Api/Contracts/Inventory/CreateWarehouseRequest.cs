namespace Nexora.Api.Contracts.Inventory;

public sealed record CreateWarehouseRequest(string Code, string Name, string? Address);
