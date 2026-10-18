using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Interfaces;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Inventory;
using Nexora.Infrastructure.Persistence.Inventory.Queries;
using Nexora.Infrastructure.Persistence.Inventory.Repositories;

namespace Nexora.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:Default is not configured. Run: dotnet user-secrets set \"ConnectionStrings:Default\" \"...\"");

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();

        // ── Inventory module ────────────────────────────────────────────────
        services.AddDbContext<InventoryDbContext>(options => options.UseSqlServer(connectionString, sql =>
        {
            sql.MigrationsHistoryTable("__EFMigrationsHistory", InventoryDbContext.Schema);
            sql.EnableRetryOnFailure();                      // transient SQL errors (§26.2)
        }));
        services.AddScoped<IInventoryUnitOfWork>(sp => sp.GetRequiredService<InventoryDbContext>());
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        services.AddScoped<IWarehouseQueries, WarehouseQueries>();

        return services;
    }
}