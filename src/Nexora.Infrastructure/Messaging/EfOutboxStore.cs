using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

using Nexora.Application.Common.Messaging.Outbox;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Messaging;

/// <summary>
/// The outbox table as the dispatcher sees it (design 15.4). A claim is a SQL Server transaction that holds row locks:
/// <c>UPDLOCK</c> so nobody else can take these rows, <c>READPAST</c> so a second dispatcher skips locked rows instead of waiting,
/// <c>ROWLOCK</c> so only those rows are locked. Two Worker instances therefore split the work and never double-send.
/// The Worker registers PlatformDbContext WITHOUT a retrying execution strategy (which forbids the explicit transaction used here).
/// </summary>
internal sealed class EfOutboxStore(PlatformDbContext db) : IOutboxStore
{
    public async Task<IOutboxClaim> ClaimAsync(int batchSize, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // The ORDER BY is applied in memory: it keeps the locking SELECT free of a sort that EF would wrap in a subquery.
            var rows = await db.OutboxMessages
                .FromSql($"""
                    SELECT TOP ({batchSize}) *
                    FROM [messaging].[OutboxMessages] WITH (UPDLOCK, READPAST, ROWLOCK)
                    WHERE [ProcessedAtUtc] IS NULL
                    ORDER BY [CreatedAtUtc], [Id]
                    """)
                .AsNoTracking()
                .ToListAsync(ct);

            var records = rows
                .OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Id)
                .Select(r => new OutboxRecord(r.Id, r.Type, r.PayloadJson, r.CorrelationId, r.CreatedAtUtc, r.RetryCount))
                .ToList();

            return new Claim(db, tx, records);
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    public async Task<PurgeResult> PurgeAsync(DateTime olderThanUtc, CancellationToken ct)
    {
        // Only PUBLISHED rows are ever deleted: an unpublished row is a promise the system still has to keep.
        var outbox = await db.OutboxMessages
            .Where(m => m.ProcessedAtUtc != null && m.ProcessedAtUtc < olderThanUtc)
            .ExecuteDeleteAsync(ct);

        var markers = await db.ProcessedMessages
            .Where(p => p.ProcessedAtUtc < olderThanUtc)
            .ExecuteDeleteAsync(ct);

        return new PurgeResult(outbox, markers);
    }

    private sealed class Claim(PlatformDbContext db, IDbContextTransaction tx, IReadOnlyList<OutboxRecord> records) : IOutboxClaim
    {
        public IReadOnlyList<OutboxRecord> Records { get; } = records;

        public Task MarkPublishedAsync(Guid id, DateTime atUtc, CancellationToken ct) =>
            db.OutboxMessages.Where(m => m.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.ProcessedAtUtc, atUtc), ct);

        public Task MarkFailedAsync(Guid id, string error, CancellationToken ct) =>
            db.OutboxMessages.Where(m => m.Id == id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.RetryCount, m => m.RetryCount + 1)
                    .SetProperty(m => m.LastError, error), ct);

        public Task CommitAsync(CancellationToken ct) => tx.CommitAsync(ct);

        // Disposing an uncommitted transaction rolls it back: the rows are released exactly as they were.
        public ValueTask DisposeAsync() => tx.DisposeAsync();
    }
}