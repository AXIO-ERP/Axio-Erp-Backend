using Microsoft.Extensions.Logging;
using Nexora.Application.Common.Messaging.Integration;

namespace Nexora.Application.Common.Messaging.Consuming;

/// <summary>
/// 🟧 Week 4's only consumer, and deliberately a boring one: it logs what arrived. Its job is to prove the whole chain works
/// (API → outbox row → dispatcher → RabbitMQ → queue → consumer → idempotency marker) before any real business consumer
/// (Week 5's purchase order, Week 6's reservation, Week 8's notifications) depends on it. It subscribes to every event
/// Inventory and Purchasing publish, so you can watch each one pass in the Worker's log.
/// </summary>
[IntegrationConsumer("diagnostics", "inventory.#", "purchasing.#")]
public sealed class DiagnosticsEventHandler(ILogger<DiagnosticsEventHandler> logger) : IIntegrationEventHandler
{
    public Task HandleAsync(IntegrationEventMessage message, CancellationToken ct)
    {
        // The payload can hold names and user ids, so it is logged only at Debug level.
        logger.LogInformation("DIAGNOSTICS received {RoutingKey} event {EventId} (correlation {CorrelationId}, {PayloadLength} bytes of payload)",
            message.RoutingKey, message.EventId, message.CorrelationId, message.PayloadJson.Length);
        logger.LogDebug("DIAGNOSTICS payload of {EventId}: {Payload}", message.EventId, message.PayloadJson);
        return Task.CompletedTask;
    }
}
