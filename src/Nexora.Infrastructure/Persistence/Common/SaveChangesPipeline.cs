using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Domain.Common;

namespace Nexora.Infrastructure.Persistence.Common;

/// <summary>
/// What every module's SaveChanges must do. A static helper (not a base class) because
/// the Identity context has to inherit IdentityUserContext, and C# allows one base class.
/// </summary>
internal static class SaveChangesPipeline
{
    public static async Task<int> RunAsync(DbContext context, IDomainEventDispatcher dispatcher, AuditTrail audit,
        Func<Task<int>> save, CancellationToken ct)
    {
        try
        {
            // 1. Domain events first: in-process handlers join the same SaveChanges (one transaction).
            await DispatchDomainEventsAsync(context, dispatcher, ct);

            // 2. Audit rows are added to the same context (design 24.2).
            var capture = audit.Capture(context);
            if (!capture.HasDeferred) return await save();

            // 3. Rare path: an audited row (a new Role or Permission) has a database-generated int key, unknown until
            //    after the INSERT. Two saves inside one explicit transaction keep audit and change atomic.
            //    Explicit transactions are incompatible with EnableRetryOnFailure, which is why the Identity
            //    context is registered without it (see Infrastructure DependencyInjection).
            await using var tx = await context.Database.BeginTransactionAsync(ct);
            var affected = await save();
            capture.Complete(context);
            await save();
            await tx.CommitAsync(ct);
            return affected;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(ex);                               // → 409
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Duplicate unique key that slipped past a handler's pre-check (a race).
            throw new ConflictException("UNIQUE_VIOLATION", "A record with the same unique value already exists.", ex);
        }
    }

    private static async Task DispatchDomainEventsAsync(DbContext context, IDomainEventDispatcher dispatcher, CancellationToken ct)
    {
        var aggregates = context.ChangeTracker.Entries<IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(a => a.DomainEvents.Count > 0)
            .ToList();

        var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
        aggregates.ForEach(a => a.ClearDomainEvents());

        foreach (var domainEvent in events)
            await dispatcher.DispatchAsync(domainEvent, ct);
    }
}