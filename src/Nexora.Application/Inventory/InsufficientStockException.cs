using FluentValidation;
using FluentValidation.Results;

using Nexora.Application.Common.Exceptions;

namespace Nexora.Application.Inventory;

/// <summary>
/// 409 INSUFFICIENT_STOCK (design 14.7): the warehouse cannot cover the request. It carries the numbers, and the
/// field of the request line that caused it, so the client can mark the exact line.
/// </summary>
public sealed class InsufficientStockException : ConflictException
{
    public InsufficientStockException(Guid productId, Guid warehouseId, int requested, int available, string field = "quantity")
        : base("INSUFFICIENT_STOCK", $"Requested {requested}, only {available} available.", details: [new ErrorDetail(field, $"Requested {requested}, only {available} available.")])
    {
        ProductId = productId;
        WarehouseId = warehouseId;
        Requested = requested;
        Available = available;
        Field = field;
    }

    public Guid ProductId { get; }
    public Guid WarehouseId { get; }
    public int Requested { get; }
    public int Available { get; }
    public string Field { get; }

    /// <summary>The same failure, re-labelled with the line it came from: "lines[2].quantityChange".</summary>
    public InsufficientStockException WithField(string field) => new(ProductId, WarehouseId, Requested, Available, field);
}

/// <summary>Small helpers so Inventory handlers report request mistakes the same way FluentValidation does: 400 with field details.</summary>
internal static class Failures
{
    public static ValidationException Field(string field, string message) => new([new ValidationFailure(field, message)]);
}