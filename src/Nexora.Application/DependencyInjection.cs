using FluentValidation;

using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Behaviors;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Inventory.Services;

namespace Nexora.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));            // outermost: times everything below
            cfg.AddOpenBehavior(typeof(AuthorizationBehavior<,>));      // 403 before we waste time validating
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));         // 400 before any business code runs
            cfg.AddOpenBehavior(typeof(AuditBehavior<,>));              // opens the audit scope for [Auditable] commands
            cfg.AddOpenBehavior(typeof(ConcurrencyRetryBehavior<,>));   // Week 3: innermost, so a retry re-runs only the handler
        });

        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        services.AddScoped<IAuditScope, AuditScope>();

        // Week 3: ONE class behind both contracts, so Purchasing (receive) and Sales (reserve) reach the same rules.
        services.AddScoped<StockService>();
        services.AddScoped<IStockService>(sp => sp.GetRequiredService<StockService>());
        services.AddScoped<IStockReservationService>(sp => sp.GetRequiredService<StockService>());
        return services;
    }
}