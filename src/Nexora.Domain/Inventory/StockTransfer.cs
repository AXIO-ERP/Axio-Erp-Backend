using Nexora.Domain.Common;
using Nexora.Domain.Inventory.Events;

namespace Nexora.Domain.Inventory;

/// <summary>🟧 Schema v2 stores a tinyint status without naming the values. A transfer is Requested for the instant it is built, then Completed in the same transaction.</summary>
public enum TransferStatus : byte
{
    Requested = 0,
    Completed = 1
}

public sealed record TransferLineInput(Guid ProductId, int Quantity, Guid? BatchId, Guid? SerialNumberId);

public sealed class StockTransferLine : Entity<Guid>
{
    private StockTransferLine() { }                               // EF Core only

    internal StockTransferLine(Guid transferId, TransferLineInput input) : base(SequentialGuid.New())
    {
        StockTransferId = transferId;
        ProductId = input.ProductId;
        Quantity = input.Quantity;
        BatchId = input.BatchId;
        SerialNumberId = input.SerialNumberId;
    }

    public Guid StockTransferId { get; private set; }
    public Guid ProductId { get; private set; }
    public int Quantity { get; private set; }                     // always positive: the direction is From -> To
    public Guid? BatchId { get; private set; }
    public Guid? SerialNumberId { get; private set; }
}

/// <summary>
/// Moves stock between two warehouses. Design 7.5: it is a PAIR of movements (minus at From, plus at To) written in ONE
/// transaction, never two independent operations that could half-succeed. This aggregate is the document; the Application
/// layer performs both legs and then calls <see cref="Complete"/>.
/// </summary>
public sealed class StockTransfer : AggregateRoot<Guid>
{
    public const int MaxLines = 200;

    private readonly List<StockTransferLine> _lines = [];

    private StockTransfer() { }                                   // EF Core only

    private StockTransfer(Guid id) : base(id) { }

    public Guid? CompanyId { get; private set; }
    public Guid FromWarehouseId { get; private set; }
    public Guid ToWarehouseId { get; private set; }
    public TransferStatus Status { get; private set; }
    public DateTime RequestedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public IReadOnlyList<StockTransferLine> Lines => _lines;

    public static StockTransfer Create(Guid fromWarehouseId, Guid toWarehouseId, Guid createdByUserId, DateTime nowUtc,
        IReadOnlyCollection<TransferLineInput> lines)
    {
        if (fromWarehouseId == Guid.Empty || toWarehouseId == Guid.Empty)
            throw new DomainException("TRANSFER_WAREHOUSE_REQUIRED", "A transfer needs a source and a destination warehouse.");
        if (fromWarehouseId == toWarehouseId)                     // Schema v2 also has CHECK (FromWarehouseId <> ToWarehouseId)
            throw new DomainException("TRANSFER_SAME_WAREHOUSE", "A transfer must go between two different warehouses.");
        if (createdByUserId == Guid.Empty) throw new DomainException("TRANSFER_USER_REQUIRED", "A transfer records who requested it.");
        if (lines.Count == 0) throw new DomainException("TRANSFER_EMPTY", "A transfer needs at least one line.");
        if (lines.Count > MaxLines) throw new DomainException("TRANSFER_TOO_LARGE", $"A transfer has at most {MaxLines} lines.");

        var transfer = new StockTransfer(SequentialGuid.New())
        {
            FromWarehouseId = fromWarehouseId,
            ToWarehouseId = toWarehouseId,
            Status = TransferStatus.Requested,
            RequestedAtUtc = nowUtc,
            CreatedByUserId = createdByUserId
        };

        var seen = new HashSet<(Guid, Guid?, Guid?)>();
        foreach (var input in lines)
        {
            if (input.Quantity <= 0)
                throw new DomainException("TRANSFER_LINE_QUANTITY_INVALID", "A transfer line quantity must be greater than zero.");

            if (!seen.Add((input.ProductId, input.BatchId, input.SerialNumberId)))
                throw new DomainException("TRANSFER_DUPLICATE_LINE", "The same product, batch and serial number appear on two lines.");

            transfer._lines.Add(new StockTransferLine(transfer.Id, input));
        }

        return transfer;
    }

    public void Complete(DateTime nowUtc)
    {
        if (Status == TransferStatus.Completed)
            throw new DomainException("TRANSFER_ALREADY_COMPLETED", "The transfer is already completed.");

        Status = TransferStatus.Completed;
        CompletedAtUtc = nowUtc;

        Raise(new StockTransferCompleted(Id, FromWarehouseId, ToWarehouseId,
            _lines.Select(l => new TransferredLine(l.ProductId, l.Quantity, l.BatchId, l.SerialNumberId)).ToList()));
    }
}
