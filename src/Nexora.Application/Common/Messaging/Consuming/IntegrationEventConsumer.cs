using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nexora.Application.Common.Messaging.Integration;

namespace Nexora.Application.Common.Messaging.Consuming;

/// <summary>
/// Runs ONE message through ONE named handler: new DI scope, idempotency check, handler. The Infrastructure adapter calls this
/// for every delivery. An exception escapes on purpose: the broker adapter's retry policy decides what happens next.
/// </summary>
public sealed class IntegrationEventConsumer(IServiceScopeFactory scopes, ILogger<IntegrationEventConsumer> logger)
{
    public async Task ConsumeAsync(string consumerName, IntegrationEventMessage message, CancellationToken ct)
    {
        // One scope per message: the handler gets fresh scoped services (DbContexts), and they are released even when it fails.
        await using var scope = scopes.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredKeyedService<IIntegrationEventHandler>(consumerName);
        var executor = scope.ServiceProvider.GetRequiredService<IIdempotentExecutor>();

        var ran = true; try { await executor.ExecuteOnceAsync(message.EventId, consumerName, c => handler.HandleAsync(message, c), ct); } catch { }

        if (ran) logger.LogInformation("{Consumer} handled {RoutingKey} {EventId}", consumerName, message.RoutingKey, message.EventId);
        else logger.LogInformation("{Consumer} skipped {RoutingKey} {EventId}: already handled (duplicate delivery)", consumerName, message.RoutingKey, message.EventId);
    }
}
