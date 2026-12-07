using Microsoft.Extensions.Logging;

namespace Nexora.Application.Common.Messaging.Outbox;

/// <summary>What one pass of the dispatcher did. The policy below turns it into "how long to sleep".</summary>
public sealed record OutboxPassResult(int Claimed, int Published, bool Failed);

/// <summary>
/// One pass of the outbox dispatcher (design 15.4): claim unprocessed rows, publish each to the broker, mark it processed.
/// It lives in Application, behind two ports, so every branch is a unit test with fakes and no RabbitMQ.
/// Guarantee: AT-LEAST-ONCE. If the process dies between "the broker confirmed" and "the row was marked", the row is sent
/// again after the restart, which is exactly why every consumer is idempotent.
/// </summary>
public sealed class OutboxPump(IOutboxStore store, IIntegrationEventPublisher publisher, OutboxOptions options, TimeProvider clock, ILogger<OutboxPump> logger)
{
    public async Task<OutboxPassResult> RunOnceAsync(CancellationToken ct)
    {
        await using var claim = await store.ClaimAsync(options.BatchSize, ct);
        if (claim.Records.Count == 0) return new OutboxPassResult(0, 0, false);

        var published = 0;
        var failed = false;

        foreach (var record in claim.Records)
        {
            try
            {
                await publisher.PublishAsync(record.ToMessage(), ct);
                await claim.MarkPublishedAsync(record.Id, clock.GetUtcNow().UtcDateTime, ct);
                published++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;                                          // shutting down: keep the marks made so far, release the rest
            }
            catch (Exception ex)
            {
                // 🟧 Stop the pass at the first failure. A failure usually means the broker is unreachable, and trying
                // the other 49 rows would cost 49 timeouts. The failed row keeps its place at the head of the queue.
                logger.LogWarning(ex, "Outbox message {OutboxId} ({RoutingKey}) could not be published; the pass stops here", record.Id, record.RoutingKey);
                await claim.MarkFailedAsync(record.Id, Truncate(ex.Message, options.MaxErrorLength), CancellationToken.None);
                failed = true;
                break;
            }
        }

        await claim.CommitAsync(CancellationToken.None);       // the marks must survive a shutdown request
        if (published > 0) logger.LogInformation("Outbox pass published {Published} of {Claimed} messages", published, claim.Records.Count);
        return new OutboxPassResult(claim.Records.Count, published, failed);
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}

/// <summary>How long the dispatcher sleeps after a pass. Pure, so the three cases are three small tests.</summary>
public static class OutboxDispatchPolicy
{
    public static TimeSpan NextDelay(OutboxPassResult result, OutboxOptions options)
    {
        if (result.Failed) return TimeSpan.FromSeconds(options.FailureDelaySeconds);                  // broker trouble: back off
        if (result.Claimed >= options.BatchSize) return TimeSpan.Zero;                               // a full batch: more is probably waiting
        return TimeSpan.FromMilliseconds(options.PollIntervalMilliseconds);                           // nothing urgent: poll
    }
}

/// <summary>The housekeeping pass (hourly): published rows and old idempotency markers are deleted after the retention period.</summary>
public sealed class OutboxMaintenance(IOutboxStore store, OutboxOptions options, TimeProvider clock, ILogger<OutboxMaintenance> logger)
{
    public async Task<PurgeResult> RunAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-options.RetentionDays);
        var result = await store.PurgeAsync(cutoff, ct);
        if (result.OutboxRows + result.ProcessedMarkers > 0)
            logger.LogInformation("Messaging housekeeping removed {Outbox} outbox rows and {Markers} idempotency markers older than {Cutoff:u}",
                result.OutboxRows, result.ProcessedMarkers, cutoff);
        return result;
    }
}
