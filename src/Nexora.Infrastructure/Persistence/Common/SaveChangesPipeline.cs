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
    /// <summary>A handler may raise events that raise events. Five rounds is generous; more means two handlers are feeding each other.</summary>
    private const int MaxEventRounds = 5;

    public static async Task<int> RunAsync(DbContext context, IDomainEventDispatcher dispatcher, AuditTrail audit, OutboxWriter outbox,
        Func<Task<int>> save, CancellationToken ct)
    {
        try
        {
            // 1. Domain events first: in-process handlers join the same SaveChanges (one transaction), and every event the
            //    catalog lists also becomes an OUTBOX ROW in that same transaction (design 15.4, Week 4).
            await DispatchDomainEventsAsync(context, dispatcher, outbox, ct);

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

    private static async Task DispatchDomainEventsAsync(DbContext context, IDomainEventDispatcher dispatcher, OutboxWriter outbox, CancellationToken ct)
    {
        // Week 3 dispatched ONE round: an event raised BY a handler was never seen. Now we loop until the tracker is quiet.
        for (var round = 0; round < MaxEventRounds; round++)
        {
            var aggregates = context.ChangeTracker.Entries<IHasDomainEvents>()
                .Select(e => e.Entity)
                .Where(a => a.DomainEvents.Count > 0)
                .ToList();

            if (aggregates.Count == 0) return;

            var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
            aggregates.ForEach(a => a.ClearDomainEvents());            // cleared BEFORE dispatch: a handler that raises again starts a new round

            foreach (var domainEvent in events)
            {
                await dispatcher.DispatchAsync(domainEvent, ct);        // in-process handlers (same transaction)
                outbox.TryEnqueue(context, domainEvent);                // and, if the catalog lists it, the outbox row
            }
        }

        var stillRaising = context.ChangeTracker.Entries<IHasDomainEvents>().Any(e => e.Entity.DomainEvents.Count > 0);
        if (stillRaising)
            throw new InvalidOperationException(
                $"Domain events kept raising more events after {MaxEventRounds} rounds. Two handlers are probably feeding each other.");
    }
}

