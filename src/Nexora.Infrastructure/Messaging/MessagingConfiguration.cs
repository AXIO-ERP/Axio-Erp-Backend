using MassTransit;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Application.Common.Messaging.Consuming;
using Nexora.Application.Common.Messaging.Integration;
using Nexora.Application.Common.Messaging.Outbox;

namespace Nexora.Infrastructure.Messaging;

/// <summary>
/// Everything MassTransit and RabbitMQ in ONE file. MassTransit is a library that talks to RabbitMQ for us; nothing outside this file
/// and <see cref="MassTransitEventPublisher"/> may mention it (an architecture test will enforce that).
/// Topology = design 15.2: one topic exchange <c>nexora.events</c>, one durable queue per consumer group, bound by routing-key patterns.
/// The API never calls this: only the Worker starts a bus.
/// </summary>
public static class MessagingConfiguration
{
    public static IServiceCollection AddNexoraMassTransit(this IServiceCollection services, IConfiguration configuration)
    {
        var options = new RabbitMqOptions();
        configuration.GetSection("RabbitMq").Bind(options);
        options.Validate();                                    // missing credentials stop the Worker at start-up, with the fix in the message
        services.AddSingleton(options);

        services.AddMassTransit(x =>
        {
            x.UsingRabbitMq((context, cfg) =>
            {
                cfg.Host(options.Host, (ushort)options.Port, options.VirtualHost, h =>
                {
                    h.Username(options.Username);
                    h.Password(options.Password);
                    h.PublisherConfirmation = true;            // Publish returns only after the broker confirmed (design 15.3)
                });

                // ── Publishing: every event goes to ONE exchange, which is a TOPIC exchange ──────────────────────
                cfg.Message<IntegrationEventMessage>(m => m.SetEntityName(MessagingTopology.EventsExchange));
                cfg.Publish<IntegrationEventMessage>(p => p.ExchangeType = "topic");

                // ── Consuming: one queue per consumer group ─────────────────────────────────────────────────────
                var subscriptions = context.GetService<IntegrationSubscriptionRegistry>()?.Subscriptions ?? [];
                IntegrationHandlerRegistration.Validate(subscriptions, context.GetRequiredService<IntegrationEventCatalog>());

                var consumer = context.GetRequiredService<IntegrationEventConsumer>();
                var retry = options.EffectiveRetryIntervalsSeconds.Select(s => TimeSpan.FromSeconds(s)).ToArray();

                foreach (var subscription in subscriptions)
                {
                    var consumerName = subscription.ConsumerName;      // a copy: the lambda below runs later, after the loop moved on

                    cfg.ReceiveEndpoint(subscription.QueueName, e =>
                    {
                        // We bind the queue ourselves, to the routing keys the handler asked for. Without this line MassTransit would
                        // also bind it to an exchange named after the message class, and every event would arrive twice.
                        e.ConfigureConsumeTopology = false;
                        foreach (var key in subscription.RoutingKeys)
                            e.Bind(MessagingTopology.EventsExchange, b => { b.ExchangeType = "topic"; b.RoutingKey = key; });

                        // Design 15.3: retry after 5 s, 30 s, 2 min. After the last retry MassTransit moves the message to
                        // the queue "<queue>_error" (🟧 its name for the design's dead-letter queue).
                        e.UseMessageRetry(r => r.Intervals(retry));

                        e.Handler<IntegrationEventMessage>(ctx => consumer.ConsumeAsync(consumerName, ctx.Message, ctx.CancellationToken));
                    });
                }
            });
        });

        services.AddSingleton<IIntegrationEventPublisher, MassTransitEventPublisher>();
        return services;
    }
}