using System.Data;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Interfaces;

namespace Nexora.Infrastructure.Persistence.Common;

/// <summary>
/// One <see cref="SqlConnection"/> per request scope, shared by every module context that can take part in a cross-module
/// transaction (Purchasing and Inventory in Week 5). Two contexts can only be in ONE database transaction when they talk through ONE
/// connection: an ADO.NET transaction belongs to a connection, and a second connection would need a distributed transaction (MSDTC),
/// which does not exist on Linux. The scope's disposal closes it; EF never disposes a connection it was handed.
/// </summary>
internal sealed class SharedSqlConnection(string connectionString) : IDisposable
{
    public SqlConnection Connection { get; } = new(connectionString);

    public void Dispose() => Connection.Dispose();
}

/// <summary>
/// 🟧 The implementation of <see cref="ICrossModuleTransaction"/> (Not specified in Nexora System Design — recommended implementation choice;
/// the design only requires "one transaction" for a goods receipt, 7.3 and 27.1, and in-process calls between modules, 22.1).
///
/// What one <c>RunAsync</c> does, per attempt: open the shared connection, begin ONE transaction, put every module context into it
/// (<c>UseTransactionAsync</c>), run <c>work</c> (which loads and changes tracked state), then <c>SaveChangesAsync</c> on every context in
/// registration order (Purchasing, then Inventory), then commit. Each module's own SaveChanges pipeline still runs, so each writes its
/// outbox rows and audit rows INTO the same transaction. Any exception rolls the whole thing back and reaches the caller unchanged.
///
/// Why the strategies are nested: Week 4 registers every module context with EnableRetryOnFailure, and EF refuses a user-started
/// transaction unless the whole unit runs inside <c>CreateExecutionStrategy().ExecuteAsync</c> of THE CONTEXT THAT SAVES. Two contexts
/// save here, so we enter both strategies (each before any transaction exists, which is when EF checks) and keep the begin / work /
/// save / commit sequence in the innermost delegate. Whichever strategy ends up doing the retrying, it retries that whole sequence,
/// never half of it. On a retry the change trackers and the queued audit rows are thrown away first, and <c>work</c> runs again from a
/// clean slate: that is why <c>work</c> must load everything it needs inside the delegate.
/// </summary>
internal sealed class CrossModuleTransaction(SharedSqlConnection shared, IEnumerable<ModuleDbContext> participants, IAuditScope audit) : ICrossModuleTransaction
{
    public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        var contexts = participants.ToList();
        if (contexts.Count == 0) throw new InvalidOperationException("No module context is registered to take part in a cross-module transaction.");

        var attempt = 0;
        return Nest(contexts, 0, () => RunAttemptAsync(contexts, work, attempt++, cancellationToken));
    }

    private static Task<T> Nest<T>(IReadOnlyList<ModuleDbContext> contexts, int index, Func<Task<T>> innermost)
    {
        if (index == contexts.Count) return innermost();

        var strategy = contexts[index].Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(() => Nest(contexts, index + 1, innermost));
    }

    private async Task<T> RunAttemptAsync<T>(IReadOnlyList<ModuleDbContext> contexts, Func<CancellationToken, Task<T>> work, int attempt, CancellationToken ct)
    {
        if (attempt > 0)
        {
            // A retry after a transient SQL error: nothing from the failed attempt may survive (not a tracked entity, not a queued audit row).
            foreach (var context in contexts) context.ChangeTracker.Clear();
            audit.ClearExplicit();
        }

        var connection = shared.Connection;
        var openedHere = false;
        if (connection.State != ConnectionState.Open)
        {
            if (connection.State != ConnectionState.Closed) await connection.CloseAsync();      // a connection that broke during the last attempt
            await connection.OpenAsync(ct);
            openedHere = true;
        }

        try
        {
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);   // disposed without Commit = rolled back

            var enlisted = new List<IDbContextTransaction>();
            try
            {
                foreach (var context in contexts)
                {
                    var wrapper = await context.Database.UseTransactionAsync(transaction, ct);
                    if (wrapper is not null) enlisted.Add(wrapper);
                }

                var result = await work(ct);

                // Fixed order. Each module's pipeline raises its domain events into outbox rows and captures its audit rows in ITS save.
                foreach (var context in contexts) await context.SaveChangesAsync(ct);

                await transaction.CommitAsync(ct);
                return result;
            }
            finally
            {
                // Hands the contexts back to "no transaction". Does not commit or roll back: the transaction is ours, not theirs.
                foreach (var wrapper in enlisted) await wrapper.DisposeAsync();
            }
        }
        finally
        {
            if (openedHere && connection.State == ConnectionState.Open) await connection.CloseAsync();
        }
    }
}