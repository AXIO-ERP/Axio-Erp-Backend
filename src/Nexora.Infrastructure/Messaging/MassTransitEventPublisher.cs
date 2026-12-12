using MassTransit;
using Nexora.Application.Common.Messaging.Integration;
using Nexora.Application.Common.Messaging.Outbox;

namespace Nexora.Infrastructure.Messaging;

/// <summary>
/// The ONLY class that sends to RabbitMQ (with <see cref="MessagingConfiguration"/>, the only one that knows MassTransit).
/// It returns when the broker has CONFIRMED the message (publisher confirms, design 15.3); any failure is an exception,
/// and the outbox pump turns an exception into "leave the row for the next pass".
/// ⚠ Written from the MassTransit 8.x API as I know it and never run in this tutorial's build environment (no RabbitMQ): Day 3's lab is the proof.
/// </summary>
internal sealed class MassTransitEventPublisher(IBus bus, RabbitMqOptions options) : IIntegrationEventPublisher
{
    public async Task PublishAsync(IntegrationEventMessage message, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.PublishTimeoutSeconds));

        try
        {
            await bus.Publish(message, context =>
            {
                context.SetRoutingKey(message.RoutingKey);       // topic exchange: the key decides which queues receive it
                context.MessageId = message.EventId;             // a redelivery keeps its id: it is the idempotency key
                context.CorrelationId = message.CorrelationId;   // the request that caused it, end to end (design 15.1)
            }, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"RabbitMQ did not confirm {message.RoutingKey} within {options.PublishTimeoutSeconds} seconds.");
        }
    }
}
