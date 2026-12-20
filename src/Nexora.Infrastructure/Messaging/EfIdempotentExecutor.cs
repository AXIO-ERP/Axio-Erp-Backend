using Microsoft.EntityFrameworkCore;

using Nexora.Application.Common.Exceptions;
using Nexora.Application.Common.Messaging.Consuming;
using Nexora.Infrastructure.Persistence.Platform;

namespace Nexora.Infrastructure.Messaging;

/// <summary>
/// "Handle each message once per consumer" (design 15.3). The order is WORK, then MARKER, saved together:
/// 1. already marked → skip (a duplicate delivery);
/// 2. run the work;
/// 3. add the marker and save. The composite primary key (MessageId, ConsumerName) is the guard: if two instances ran the same
///    message at the same moment, the second INSERT fails, is reported as ConflictException by the SaveChanges pipeline, and counts as a duplicate.
/// If the work writes through the SAME PlatformDbContext (Week 8's notifications do), its rows and the marker commit atomically.
/// Work that touches anything else (e-mail, another database) can run twice after a crash between work and marker, so it must tolerate a rerun.
/// </summary>
internal sealed class EfIdempotentExecutor(PlatformDbContext db, TimeProvider clock) : IIdempotentExecutor
{
    public async Task<bool> ExecuteOnceAsync(Guid messageId, string consumerName, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        var alreadyDone = await db.ProcessedMessages.AsNoTracking()
            .AnyAsync(p => p.MessageId == messageId && p.ConsumerName == consumerName, ct);
        if (alreadyDone) return false;

        await work(ct);

        db.ProcessedMessages.Add(new ProcessedMessage(messageId, consumerName, clock.GetUtcNow().UtcDateTime));
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (ConflictException)
        {
            return false;                                  // another instance finished this message first
        }
    }
}