using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Nexora.Application.Common.Messaging.Integration;
using Nexora.Application.Common.Messaging.Outbox;
using Nexora.Infrastructure.Persistence.Platform;
using Nexora.Worker;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// The SQL Server half of the dispatcher, with NO broker: claiming rows with UPDLOCK/READPAST, marking, purging.
/// The Worker's container is built but never started, so no dispatcher loop and no RabbitMQ connection exist.
/// </summary>
[Collection("api")]
public sealed class OutboxStoreTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private IHost _worker = null!;

    public async Task InitializeAsync()
    {
        _worker = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = factory.SqlConnectionString,
                ["RabbitMq:Username"] = "unused",
                ["RabbitMq:Password"] = "unused"
            }))
            .ConfigureServices((ctx, services) => services.AddNexoraWorker(ctx.Configuration))
            .Build();

        // A clean slate: this test counts rows.
        await factory.InScopeAsync(sp => sp.GetRequiredService<PlatformDbContext>().OutboxMessages.ExecuteDeleteAsync());
    }

    public Task DisposeAsync() { _worker.Dispose(); return Task.CompletedTask; }

    private async Task<List<Guid>> InsertRowsAsync(int count)
    {
        var ids = new List<Guid>();
        await factory.InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<PlatformDbContext>();
            for (var i = 0; i < count; i++)
            {
                var draft = new OutboxDraft(Guid.NewGuid(), "inventory.product.created", DateTime.UtcNow.AddMilliseconds(i), "{}");
                ids.Add(draft.EventId);
                db.OutboxMessages.Add(OutboxMessage.From(draft, null));
            }
            return await db.SaveChangesAsync();
        });
        return ids;
    }

    [Fact]
    public async Task Two_dispatchers_claiming_at_the_same_time_get_different_rows()
    {
        var inserted = await InsertRowsAsync(10);
        await using var scopeA = _worker.Services.CreateAsyncScope();
        await using var scopeB = _worker.Services.CreateAsyncScope();

        await using var claimA = await scopeA.ServiceProvider.GetRequiredService<IOutboxStore>().ClaimAsync(5, CancellationToken.None);
        await using var claimB = await scopeB.ServiceProvider.GetRequiredService<IOutboxStore>().ClaimAsync(5, CancellationToken.None);   // READPAST: skips A's locked rows instead of waiting

        var a = claimA.Records.Select(r => r.Id).ToList();
        var b = claimB.Records.Select(r => r.Id).ToList();
        a.Should().HaveCount(5);
        b.Should().HaveCount(5);
        a.Intersect(b).Should().BeEmpty("a row is owned by exactly one dispatcher while its claim is open");
        a.Concat(b).Should().BeEquivalentTo(inserted);
    }

    [Fact]
    public async Task Rows_are_claimed_oldest_first_and_marking_published_removes_them_from_the_next_claim()
    {
        var inserted = await InsertRowsAsync(3);
        await using var scope = _worker.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();

        await using (var claim = await store.ClaimAsync(2, CancellationToken.None))
        {
            claim.Records.Select(r => r.Id).Should().Equal(inserted.Take(2), "oldest first");
            await claim.MarkPublishedAsync(claim.Records[0].Id, DateTime.UtcNow, CancellationToken.None);
            await claim.MarkFailedAsync(claim.Records[1].Id, "broker down", CancellationToken.None);
            await claim.CommitAsync(CancellationToken.None);
        }

        await using var next = await store.ClaimAsync(10, CancellationToken.None);
        next.Records.Select(r => r.Id).Should().Equal(inserted.Skip(1), "the published row is gone; the failed one keeps its place at the head");
        next.Records[0].RetryCount.Should().Be(1);
    }

    [Fact]
    public async Task A_claim_that_is_disposed_without_committing_releases_the_rows_untouched()
    {
        var inserted = await InsertRowsAsync(2);
        await using var scope = _worker.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();

        await using (var claim = await store.ClaimAsync(10, CancellationToken.None))
            await claim.MarkPublishedAsync(claim.Records[0].Id, DateTime.UtcNow, CancellationToken.None);      // no CommitAsync: rolled back

        await using var again = await store.ClaimAsync(10, CancellationToken.None);
        again.Records.Select(r => r.Id).Should().Equal(inserted);
    }

    [Fact]
    public async Task Purge_deletes_only_old_published_rows_and_old_markers()
    {
        var inserted = await InsertRowsAsync(3);
        await using var scope = _worker.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        await using (var claim = await store.ClaimAsync(2, CancellationToken.None))
        {
            await claim.MarkPublishedAsync(claim.Records[0].Id, DateTime.UtcNow.AddDays(-30), CancellationToken.None);   // old and published
            await claim.MarkPublishedAsync(claim.Records[1].Id, DateTime.UtcNow, CancellationToken.None);                // published today
            await claim.CommitAsync(CancellationToken.None);
        }

        var result = await store.PurgeAsync(DateTime.UtcNow.AddDays(-7), CancellationToken.None);

        result.OutboxRows.Should().Be(1);
        var left = await factory.InScopeAsync(sp => sp.GetRequiredService<PlatformDbContext>().OutboxMessages.Select(m => m.Id).ToListAsync());
        left.Should().BeEquivalentTo(inserted.Skip(1), "the unpublished row must never be purged, however old");
    }
}