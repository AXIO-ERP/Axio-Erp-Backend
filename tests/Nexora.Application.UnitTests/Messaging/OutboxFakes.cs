using Nexora.Application.Common.Messaging.Integration;
using Nexora.Application.Common.Messaging.Outbox;

namespace Nexora.Application.UnitTests.Messaging;

internal sealed class FakeOutboxClaim(IReadOnlyList<OutboxRecord> records) : IOutboxClaim
{
    public IReadOnlyList<OutboxRecord> Records { get; } = records;
    public List<Guid> Published { get; } = [];
    public Dictionary<Guid, string> Failed { get; } = [];
    public int Commits { get; private set; }
    public bool Disposed { get; private set; }

    public Task MarkPublishedAsync(Guid id, DateTime atUtc, CancellationToken ct) { Published.Add(id); return Task.CompletedTask; }
    public Task MarkFailedAsync(Guid id, string error, CancellationToken ct) { Failed[id] = error; return Task.CompletedTask; }
    public Task CommitAsync(CancellationToken ct) { Commits++; return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

internal sealed class FakeOutboxStore : IOutboxStore
{
    public List<OutboxRecord> Rows { get; } = [];
    public FakeOutboxClaim? LastClaim { get; private set; }
    public int? LastBatchSize { get; private set; }
    public DateTime? LastPurgeCutoff { get; private set; }
    public PurgeResult PurgeReturns { get; set; } = new(0, 0);

    public Task<IOutboxClaim> ClaimAsync(int batchSize, CancellationToken ct)
    {
        LastBatchSize = batchSize;
        LastClaim = new FakeOutboxClaim(Rows.Take(batchSize).ToList());
        return Task.FromResult<IOutboxClaim>(LastClaim);
    }

    public Task<PurgeResult> PurgeAsync(DateTime olderThanUtc, CancellationToken ct)
    {
        LastPurgeCutoff = olderThanUtc;
        return Task.FromResult(PurgeReturns);
    }

    public static OutboxRecord Row(string key = "purchasing.pr.approved", string json = "{}", int retries = 0) =>
        new(Guid.NewGuid(), key, json, Guid.NewGuid(), new DateTime(2026, 11, 3, 8, 0, 0, DateTimeKind.Utc), retries);
}

internal sealed class FakePublisher : IIntegrationEventPublisher
{
    public List<IntegrationEventMessage> Sent { get; } = [];
    public Func<IntegrationEventMessage, Exception?>? FailWhen { get; set; }
    public Action<IntegrationEventMessage>? OnSend { get; set; }

    public Task PublishAsync(IntegrationEventMessage message, CancellationToken ct)
    {
        var error = FailWhen?.Invoke(message);
        if (error is not null) return Task.FromException(error);
        Sent.Add(message);
        OnSend?.Invoke(message);
        return Task.CompletedTask;
    }
}
