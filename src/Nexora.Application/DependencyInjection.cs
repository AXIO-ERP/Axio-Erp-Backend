using FluentValidation;

using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Behaviors;

namespace Nexora.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));         // outermost: times everything below
            cfg.AddOpenBehavior(typeof(AuthorizationBehavior<,>));   // 403 before we waste time validating
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));      // 400 before any business code runs
            cfg.AddOpenBehavior(typeof(AuditBehavior<,>));           // opens the audit scope for [Auditable] commands
        });

        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        services.AddScoped<IAuditScope, AuditScope>();
        return services;
    }
}