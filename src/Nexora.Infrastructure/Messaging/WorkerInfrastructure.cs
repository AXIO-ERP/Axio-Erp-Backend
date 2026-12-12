using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Application;
using Nexora.Application.Common.Auditing;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging.Consuming;
using Nexora.Application.Common.Messaging.Outbox;
using Nexora.Domain.Common;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Messaging;

/// <summary>
/// The Worker's OWN composition root (design 3.2: the Worker is a separate process with its own dependencies).
/// It deliberately does NOT call AddApplication or AddInfrastructure: the Worker has no controllers, no MediatR pipeline, no ASP.NET
/// Identity and, above all, no JWT signing key. A process that cannot sign tokens cannot leak the key that signs them.
/// </summary>
public static class WorkerInfrastructure
{
    public static IServiceCollection AddNexoraWorkerInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured (set it with dotnet user-secrets).");

        services.AddSingleton(TimeProvider.System);
        services.AddIntegrationEventCatalog();                 // the same list the API uses to write outbox rows

        // The ONE database context the Worker needs. No EnableRetryOnFailure: EfOutboxStore opens an explicit transaction
        // that spans several calls, which a retrying execution strategy refuses.
        services.AddDbContext<PlatformDbContext>(options => options.UseSqlServer(connectionString, sql =>
            sql.MigrationsHistoryTable("__EFMigrationsHistory", PlatformDbContext.Schema)));

        // PlatformDbContext is a ModuleDbContext, so it asks for the pipeline's collaborators. In the Worker none of them has a real job:
        services.AddScoped<IDomainEventDispatcher, NoDomainEvents>();       // no aggregates are saved here, so no events are raised
        services.AddScoped<IAuditScope, AuditScope>();
        services.AddScoped<AuditTrail>();
        services.AddScoped<ICurrentUserService, NoCurrentUser>();           // nobody is "logged in" inside a background process
        services.AddScoped<IRequestContext, NoRequestContext>();
        services.AddScoped<OutboxWriter>();

        var outbox = configuration.GetSection("Outbox").Get<OutboxOptions>() ?? new OutboxOptions();
        services.AddSingleton(outbox);
        services.AddScoped<IOutboxStore, EfOutboxStore>();
        services.AddScoped<IIdempotentExecutor, EfIdempotentExecutor>();
        services.AddScoped<OutboxPump>();
        services.AddScoped<OutboxMaintenance>();
        services.AddSingleton<IntegrationEventConsumer>();                  // singleton: it makes its own scope for every message

        return services.AddNexoraMassTransit(configuration);
    }

    private sealed class NoDomainEvents : IDomainEventDispatcher
    {
        public Task DispatchAsync(IDomainEvent domainEvent, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoCurrentUser : ICurrentUserService
    {
        public Guid? UserId => null;
        public bool IsAuthenticated => false;
        public Guid? EmployeeId => null;
    }

    private sealed class NoRequestContext : IRequestContext
    {
        public string? IpAddress => null;
        public string? UserAgent => null;
        public Guid? CorrelationId => null;
    }
}
