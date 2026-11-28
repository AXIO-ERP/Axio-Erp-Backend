using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

public sealed record AdjustmentLineInput(Guid ProductId, int QuantityChange, Guid? BatchId, Guid? SerialNumberId);

public sealed class StockAdjustmentLine : Entity<Guid>
{
    private StockAdjustmentLine() { }                             // EF Core only

    internal StockAdjustmentLine(Guid adjustmentId, AdjustmentLineInput input) : base(SequentialGuid.New())
    {
        StockAdjustmentId = adjustmentId;
        ProductId = input.ProductId;
        QuantityChange = input.QuantityChange;
        BatchId = input.BatchId;
        SerialNumberId = input.SerialNumberId;
    }

    public Guid StockAdjustmentId { get; private set; }
    public Guid ProductId { get; private set; }
    public int QuantityChange { get; private set; }               // signed; Schema v2: CHECK <> 0
    public Guid? BatchId { get; private set; }
    public Guid? SerialNumberId { get; private set; }
}

/// <summary>
/// A manual correction of stock in one warehouse: a count that disagrees with the system, damage, loss, an opening balance.
/// Design 7.5: it must give a reason. The document is kept; the effect on the shelf is written to the ledger by the
/// Application layer in the same transaction.
/// </summary>
public sealed class StockAdjustment : AggregateRoot<Guid>
{
    public const int ReasonCodeMaxLength = 100;                   // Schema v2: nvarchar(100)
    public const int MaxLines = 200;                              // 🟧 keeps one request (and one transaction) a sensible size

    private readonly List<StockAdjustmentLine> _lines = [];

    private StockAdjustment() { ReasonCode = null!; }             // EF Core only

    private StockAdjustment(Guid id) : base(id) { ReasonCode = null!; }

    public Guid? CompanyId { get; private set; }
    public Guid WarehouseId { get; private set; }
    public string ReasonCode { get; private set; }
    public Guid AdjustedByUserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public IReadOnlyList<StockAdjustmentLine> Lines => _lines;

    public static StockAdjustment Create(Guid warehouseId, string reasonCode, Guid adjustedByUserId, DateTime nowUtc,
        IReadOnlyCollection<AdjustmentLineInput> lines)
    {
        if (warehouseId == Guid.Empty) throw new DomainException("ADJUSTMENT_WAREHOUSE_REQUIRED", "An adjustment happens in one warehouse.");
        if (adjustedByUserId == Guid.Empty) throw new DomainException("ADJUSTMENT_USER_REQUIRED", "An adjustment records who made it.");
        if (lines.Count == 0) throw new DomainException("ADJUSTMENT_EMPTY", "An adjustment needs at least one line.");
        if (lines.Count > MaxLines) throw new DomainException("ADJUSTMENT_TOO_LARGE", $"An adjustment has at most {MaxLines} lines.");

        var adjustment = new StockAdjustment(SequentialGuid.New())
        {
            WarehouseId = warehouseId,
            ReasonCode = NormalizeReason(reasonCode),
            AdjustedByUserId = adjustedByUserId,
            CreatedAtUtc = nowUtc
        };

        var seen = new HashSet<(Guid, Guid?, Guid?)>();
        foreach (var input in lines)
        {
            if (input.QuantityChange == 0)
                throw new DomainException("ADJUSTMENT_LINE_ZERO", "An adjustment line cannot change the quantity by zero.");

            // One line per product/batch/serial keeps the effect of a document unambiguous.
            if (!seen.Add((input.ProductId, input.BatchId, input.SerialNumberId)))
                throw new DomainException("ADJUSTMENT_DUPLICATE_LINE", "The same product, batch and serial number appear on two lines.");

            adjustment._lines.Add(new StockAdjustmentLine(adjustment.Id, input));
        }

        return adjustment;
    }

    /// <summary>🟧 Schema v2 stores a "reason code" but the design does not fix the list, so codes are free: UPPER_SNAKE, e.g. COUNT_CORRECTION, DAMAGED.</summary>
    private static string NormalizeReason(string? reasonCode)
    {
        var value = reasonCode?.Trim().ToUpperInvariant().Replace(' ', '_');

        if (string.IsNullOrEmpty(value))
            throw new DomainException("ADJUSTMENT_REASON_REQUIRED", "An adjustment must give a reason code.");
        if (value.Length > ReasonCodeMaxLength || !value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new DomainException("ADJUSTMENT_REASON_INVALID", "Reason code may contain only letters, digits and underscores.");

        return value;
    }
}
