using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Messaging.Consuming;
using Nexora.Infrastructure.Messaging;

namespace Nexora.Worker;

/// <summary>
/// Everything the Worker registers, in ONE public method, so a test can build the same container as Program.cs
/// without starting a host (see Architecture.Tests: "every integration handler is registered in the Worker").
/// </summary>
public static class WorkerComposition
{
    public static IServiceCollection AddNexoraWorker(this IServiceCollection services, IConfiguration configuration)
    {
        // The Worker's OWN composition root: database context, outbox store, idempotency, MassTransit. No Identity, no JWT key.
        services.AddNexoraWorkerInfrastructure(configuration);

        // Consumers: one line per handler. Its [IntegrationConsumer] attribute names the queue and the routing keys.
        services.AddIntegrationEventHandler<DiagnosticsEventHandler>();

        // The background loops. They start AFTER the bus (registration order = start order).
        services.AddHostedService<OutboxDispatcherService>();
        return services;
    }
}