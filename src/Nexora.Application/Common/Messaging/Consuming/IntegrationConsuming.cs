using Nexora.Application.Common.Messaging.Integration;

namespace Nexora.Application.Common.Messaging.Consuming;

/// <summary>
/// What a consumer does with a message. Broker-agnostic on purpose: nothing here knows MassTransit or RabbitMQ, so a handler is
/// a plain class that a unit test can call. The adapter that connects it to a queue is two small files in Infrastructure.
/// </summary>
public interface IIntegrationEventHandler
{
    Task HandleAsync(IntegrationEventMessage message, CancellationToken ct);
}

/// <summary>
/// Declares which events a handler wants. The consumer name becomes the queue name <c>q.&lt;name&gt;.events</c> (design 15.2: one queue
/// per consumer group); the routing keys are bound with topic patterns (<c>*</c> = one word, <c>#</c> = any number of words).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class IntegrationConsumerAttribute(string consumerName, params string[] routingKeys) : Attribute
{
    public string ConsumerName { get; } = consumerName;
    public IReadOnlyList<string> RoutingKeys { get; } = routingKeys;
}

public sealed record IntegrationSubscription(string ConsumerName, IReadOnlyList<string> RoutingKeys)
{
    public string QueueName => $"q.{ConsumerName}.events";
}

/// <summary>
/// "Do this work for this message at most once per consumer" (design 15.3). The work and the marker are written in the same
/// database transaction when the work uses the same context, so a crash cannot leave one without the other.
/// Returns false when this consumer already handled the message (a duplicate delivery), true when it ran the work now.
/// </summary>
public interface IIdempotentExecutor
{
    Task<bool> ExecuteOnceAsync(Guid messageId, string consumerName, Func<CancellationToken, Task> work, CancellationToken ct);
}
