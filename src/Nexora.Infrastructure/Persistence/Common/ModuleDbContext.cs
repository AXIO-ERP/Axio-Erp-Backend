using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Interfaces;
using Nexora.Domain.Common;

namespace Nexora.Infrastructure.Persistence.Common;

public abstract class ModuleDbContext(DbContextOptions options, IDomainEventDispatcher dispatcher) : DbContext(options)
{
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        try
        {
            // Dispatch BEFORE saving so in-process handlers join the same SaveChanges (one transaction).
            await DispatchDomainEventsAsync(cancellationToken);
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException(ex);                         // → 409
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Safety net: duplicate unique key that slipped past the handler's pre-check (a race).
            throw new ConflictException("UNIQUE_VIOLATION", "A record with the same unique value already exists.", ex);
        }
    }

    private async Task DispatchDomainEventsAsync(CancellationToken ct)
    {
        var aggregates = ChangeTracker.Entries<IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(a => a.DomainEvents.Count > 0)
            .ToList();

        var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
        aggregates.ForEach(a => a.ClearDomainEvents());

        foreach (var domainEvent in events)
            await dispatcher.DispatchAsync(domainEvent, ct);
    }
}
