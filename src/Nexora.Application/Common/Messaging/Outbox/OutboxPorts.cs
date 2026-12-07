using Nexora.Application.Common.Messaging.Integration;

namespace Nexora.Application.Common.Messaging.Outbox;

/// <summary>One unprocessed row of messaging.OutboxMessages, as the dispatcher sees it.</summary>
public sealed record OutboxRecord(Guid Id, string RoutingKey, string PayloadJson, Guid? CorrelationId, DateTime CreatedAtUtc, int RetryCount)
{
    public IntegrationEventMessage ToMessage() => new(Id, RoutingKey, CreatedAtUtc, CorrelationId, PayloadJson);
}

/// <summary>Sends one message to the broker and returns only when the broker CONFIRMED it (publisher confirms, design 15.3).</summary>
public interface IIntegrationEventPublisher
{
    Task PublishAsync(IntegrationEventMessage message, CancellationToken ct);
}

/// <summary>
/// A batch of rows this dispatcher instance owns until <see cref="CommitAsync"/>. While a claim is open no other dispatcher
/// can take the same rows, so two Worker instances never publish the same message twice by accident.
/// </summary>
public interface IOutboxClaim : IAsyncDisposable
{
    IReadOnlyList<OutboxRecord> Records { get; }
    Task MarkPublishedAsync(Guid id, DateTime atUtc, CancellationToken ct);
    Task MarkFailedAsync(Guid id, string error, CancellationToken ct);
    /// <summary>Makes the marks permanent and releases the rows. Disposing without committing releases them untouched.</summary>
    Task CommitAsync(CancellationToken ct);
}

public sealed record PurgeResult(int OutboxRows, int ProcessedMarkers);

public interface IOutboxStore
{
    Task<IOutboxClaim> ClaimAsync(int batchSize, CancellationToken ct);

    /// <summary>Deletes published outbox rows and idempotency markers older than the cut-off. Unpublished rows are never touched.</summary>
    Task<PurgeResult> PurgeAsync(DateTime olderThanUtc, CancellationToken ct);
}

/// <summary>Bound from the "Outbox" configuration section. 🟧 every number here is a recommended default, not a design value.</summary>
public sealed class OutboxOptions
{
    public int BatchSize { get; set; } = 50;
    public int PollIntervalMilliseconds { get; set; } = 1000;
    public int FailureDelaySeconds { get; set; } = 5;
    public int RetentionDays { get; set; } = 7;
    public int MaintenanceIntervalMinutes { get; set; } = 60;
    public int MaxErrorLength { get; set; } = 1000;            // Schema v2: LastError nvarchar(1000)
}
