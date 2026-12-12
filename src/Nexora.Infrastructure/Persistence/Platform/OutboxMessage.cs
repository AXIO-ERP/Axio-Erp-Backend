using Nexora.Application.Common.Messaging.Integration;

namespace Nexora.Infrastructure.Persistence.Platform;

/// <summary>One row of messaging.OutboxMessages (design 15.4, Schema v2). Written in the SAME transaction as the business change.</summary>
public sealed class OutboxMessage
{
    private OutboxMessage() { Type = null!; PayloadJson = null!; }          // EF Core only

    public Guid Id { get; private set; }
    /// <summary>🟧 Holds the routing key (<c>purchasing.pr.approved</c>): the one thing the dispatcher needs to publish the row.</summary>
    public string Type { get; private set; }
    public string PayloadJson { get; private set; }
    public Guid? CorrelationId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public int RetryCount { get; private set; }
    public string? LastError { get; private set; }

    public static OutboxMessage From(OutboxDraft draft, Guid? correlationId) => new()
    {
        Id = draft.EventId,
        Type = draft.RoutingKey,
        PayloadJson = draft.PayloadJson,
        CorrelationId = correlationId,
        CreatedAtUtc = draft.OccurredAtUtc
    };
}

/// <summary>One row of messaging.ProcessedMessages: "this consumer already handled this message" (design 15.3).</summary>
public sealed class ProcessedMessage
{
    private ProcessedMessage() { ConsumerName = null!; }                    // EF Core only

    public ProcessedMessage(Guid messageId, string consumerName, DateTime processedAtUtc)
    {
        MessageId = messageId;
        ConsumerName = consumerName;
        ProcessedAtUtc = processedAtUtc;
    }

    public Guid MessageId { get; private set; }
    public string ConsumerName { get; private set; }
    public DateTime ProcessedAtUtc { get; private set; }
}
