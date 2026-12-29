using System.Data;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

namespace Nexora.Infrastructure.Persistence.Purchasing.Repositories;

internal sealed class PurchaseOrderRepository(PurchasingDbContext db) : IPurchaseOrderRepository
{
    // Tracked WITH its lines: the aggregate is always loaded and saved whole. The tracked RowVersion is the concurrency token that
    // stops two clerks receiving the same order at once from over-receiving it.
    public Task<PurchaseOrder?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.PurchaseOrders.Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);

    public Task<bool> ExistsForRequestAsync(Guid purchaseRequestId, CancellationToken ct) =>
        db.PurchaseOrders.AsNoTracking().AnyAsync(o => o.PurchaseRequestId == purchaseRequestId, ct);

    public Task<bool> SupplierHasOpenOrdersAsync(Guid supplierId, CancellationToken ct) =>
        db.PurchaseOrders.AsNoTracking().AnyAsync(o => o.SupplierId == supplierId
            && (o.Status == PurchaseOrderStatus.Issued || o.Status == PurchaseOrderStatus.PartiallyReceived), ct);

    public void Add(PurchaseOrder order) => db.PurchaseOrders.Add(order);
}

internal sealed class GoodsReceiptRepository(PurchasingDbContext db) : IGoodsReceiptRepository
{
    public void Add(GoodsReceipt receipt) => db.GoodsReceipts.Add(receipt);     // its lines and serial rows are added with it (graph)
}

internal sealed class SupplierInvoiceRepository(PurchasingDbContext db) : ISupplierInvoiceRepository
{
    public Task<SupplierInvoice?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.SupplierInvoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, ct);

    // The default SQL Server collation is case-insensitive, so "inv-1" finds "INV-1": the same rule the unique index applies.
    public Task<bool> ExistsAsync(Guid supplierId, string invoiceNumber, CancellationToken ct) =>
        db.SupplierInvoices.AsNoTracking().AnyAsync(i => i.SupplierId == supplierId && i.InvoiceNumber == invoiceNumber, ct);

    public void Add(SupplierInvoice invoice) => db.SupplierInvoices.Add(invoice);
}

internal sealed class PurchasingDocumentNumbers(PurchasingDbContext db) : IPurchasingDocumentNumbers
{
    /// <summary>🟧 "PO-000042" (Schema v2: "Generated from a SQL SEQUENCE").</summary>
    public async Task<string> NextPurchaseOrderAsync(CancellationToken ct) => $"PO-{await NextAsync("PurchaseOrderNumbers", ct):D6}";

    /// <summary>🟧 "GR-000042". Schema v2 requires a unique ReceiptNumber and names no source for it.</summary>
    public async Task<string> NextGoodsReceiptAsync(CancellationToken ct) => $"GR-{await NextAsync("GoodsReceiptNumbers", ct):D6}";

    /// <summary>
    /// Same technique as the purchase request numbers, for the same reasons: a SEQUENCE is not transactional (a failed INSERT just skips a
    /// number, and gaps are harmless), and plain ADO.NET because EF would wrap NEXT VALUE FOR in a derived table, which SQL Server refuses.
    /// The sequence name is one of two constants above, never user input. If a transaction happens to be open on the shared connection
    /// the command must say so (SqlClient refuses a command without the pending transaction); the handlers ask BEFORE they start one.
    /// </summary>
    private async Task<long> NextAsync(string sequence, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere) await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT NEXT VALUE FOR [purchasing].[{sequence}]";
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
        }
        finally
        {
            if (openedHere) await db.Database.CloseConnectionAsync();
        }
    }
}