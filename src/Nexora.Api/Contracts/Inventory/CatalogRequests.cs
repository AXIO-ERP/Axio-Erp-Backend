namespace Nexora.Api.Contracts.Inventory;

// ── Categories ────────────────────────────────────────────────────────────────────────────────────
public sealed record CategoryRequest(string Name, int? ParentCategoryId);

// ── Products ──────────────────────────────────────────────────────────────────────────────────────
/// <summary>Everything a new product needs. SKU, TracksBatches and TracksSerials are fixed from this moment on.</summary>
public sealed record CreateProductRequest(
    string Sku, string Name, int CategoryId, string? Barcode,
    decimal UnitPrice, decimal UnitCost, int MinStockLevel,
    bool TracksBatches, bool TracksSerials);

/// <summary>
/// PUT = full replace of the editable fields: send all of them, every time. The SKU and the tracking flags are not here
/// because they cannot change after creation (a PUT that carried them would only invite a silent ignore).
/// </summary>
public sealed record UpdateProductRequest(
    string Name, int CategoryId, string? Barcode,
    decimal UnitPrice, decimal UnitCost, int MinStockLevel);

public sealed record CreateBatchRequest(string BatchNumber, DateOnly? ExpirationDate, DateOnly? ReceivedDate);

public sealed record RegisterSerialsRequest(IReadOnlyList<string>? SerialValues);
