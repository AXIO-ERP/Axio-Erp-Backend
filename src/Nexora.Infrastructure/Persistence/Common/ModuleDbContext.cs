using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Interfaces;

namespace Nexora.Infrastructure.Persistence.Common;

/// <summary>Base class for module contexts. Behaviour lives in <see cref="SaveChangesPipeline"/>.</summary>
public abstract class ModuleDbContext(DbContextOptions options, IDomainEventDispatcher dispatcher, AuditTrail audit) : DbContext(options)
{
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default) =>
        SaveChangesPipeline.RunAsync(this, dispatcher, audit, () => base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken), cancellationToken);
}