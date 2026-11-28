using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

/// <summary>
/// A lot of one product that was received together and shares an expiration date (design 7.5: expiration lives on the
/// batch, never on the product). Quantities per batch are NOT stored here: they are derived from the ledger.
/// </summary>
public sealed class Batch : Entity<Guid>, IAuditedEntity
{
    public const int NumberMaxLength = 50;                        // Schema v2: nvarchar(50)

    private Batch() { BatchNumber = null!; }                      // EF Core only

    private Batch(Guid id, Guid productId, string batchNumber, DateOnly receivedDate, DateOnly? expirationDate) : base(id)
    {
        ProductId = productId;
        BatchNumber = batchNumber;
        ReceivedDate = receivedDate;
        ExpirationDate = expirationDate;
    }

    public Guid ProductId { get; private set; }
    public string BatchNumber { get; private set; }
    public DateOnly? ExpirationDate { get; private set; }
    public DateOnly ReceivedDate { get; private set; }

    public static Batch Create(Guid productId, string batchNumber, DateOnly receivedDate, DateOnly? expirationDate)
    {
        var number = batchNumber?.Trim().ToUpperInvariant();

        if (productId == Guid.Empty) throw new DomainException("BATCH_PRODUCT_REQUIRED", "A batch belongs to a product.");
        if (string.IsNullOrEmpty(number)) throw new DomainException("BATCH_NUMBER_INVALID", "Batch number is required.");
        if (number.Length > NumberMaxLength) throw new DomainException("BATCH_NUMBER_INVALID", $"Batch number must be at most {NumberMaxLength} characters.");

        if (expirationDate is not null && expirationDate < receivedDate)
            throw new DomainException("BATCH_EXPIRY_BEFORE_RECEIPT", "A batch cannot expire before the day it was received.");

        return new Batch(SequentialGuid.New(), productId, number, receivedDate, expirationDate);
    }

    /// <summary>A batch is expired the day AFTER its expiration date.</summary>
    public bool IsExpired(DateOnly today) => ExpirationDate is { } expiry && expiry < today;
}
