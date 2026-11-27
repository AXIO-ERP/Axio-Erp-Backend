using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Interfaces;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;
using Nexora.Infrastructure.Persistence.Common;

namespace Nexora.Infrastructure.Persistence.Inventory;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options, IDomainEventDispatcher dispatcher, AuditTrail audit)
    : ModuleDbContext(options, dispatcher, audit), IInventoryUnitOfWork
{
    public const string Schema = "inventory";

    public DbSet<Warehouse> Warehouses => Set<Warehouse>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        // Auto-discover only THIS module's configurations
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(InventoryDbContext).Assembly,
            t => t.Namespace == typeof(InventoryDbContext).Namespace + ".Configurations");
    }
}