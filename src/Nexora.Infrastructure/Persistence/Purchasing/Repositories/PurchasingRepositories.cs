using System.Data;

using Microsoft.EntityFrameworkCore;

using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;

namespace Nexora.Infrastructure.Persistence.Purchasing.Repositories;

internal sealed class SupplierRepository(PurchasingDbContext db) : ISupplierRepository
{
    // The global query filter hides soft-deleted suppliers: to a handler they simply do not exist.
    public Task<Supplier?> GetByIdAsync(Guid id, CancellationToken ct) => db.Suppliers.FirstOrDefaultAsync(s => s.Id == id, ct);

    public void Add(Supplier supplier) => db.Suppliers.Add(supplier);
}

internal sealed class PurchaseRequestRepository(PurchasingDbContext db) : IPurchaseRequestRepository
{
    // Tracked WITH its lines: the aggregate is always loaded and saved whole. The tracked RowVersion is the concurrency token.
    public Task<PurchaseRequest?> GetByIdAsync(Guid id, CancellationToken ct) =>
        db.PurchaseRequests.Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == id, ct);

    public void Add(PurchaseRequest request) => db.PurchaseRequests.Add(request);

    public void Remove(PurchaseRequest request) => db.PurchaseRequests.Remove(request);   // lines go with it (cascade)
}

internal sealed class PurchaseRequestNumberGenerator(PurchasingDbContext db) : IPurchaseRequestNumberGenerator
{
    /// <summary>
    /// 🟧 "PR-000042". The number comes from the SEQUENCE, so two requests created in the same millisecond can never share one.
    /// A SEQUENCE is not transactional: if the INSERT later fails, that number is simply skipped. Gaps are normal and harmless.
    /// Plain ADO.NET on purpose: EF's SqlQuery&lt;long&gt;(...).SingleAsync() would wrap the statement in a derived table
    /// (SELECT TOP(2) ... FROM (SELECT NEXT VALUE FOR ...) AS s), and SQL Server refuses NEXT VALUE FOR inside a derived table.
    /// No EF transaction is open at this point (the handler asks for the number before it saves), so the command needs none.
    /// </summary>
    public async Task<string> NextAsync(CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere) await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT NEXT VALUE FOR [purchasing].[PurchaseRequestNumbers]";
            var next = Convert.ToInt64(await command.ExecuteScalarAsync(ct));
            return $"PR-{next:D6}";
        }
        finally
        {
            if (openedHere) await db.Database.CloseConnectionAsync();
        }
    }
}