using FluentAssertions;

using Microsoft.Extensions.Logging;

using Nexora.Application.Common.Messaging.Outbox;
using Nexora.Application.UnitTests.Identity;

namespace Nexora.Application.UnitTests.Messaging;

public class OutboxPumpTests
{
    private readonly FakeOutboxStore _store = new();
    private readonly FakePublisher _publisher = new();
    private readonly OutboxOptions _options = new() { BatchSize = 3 };
    private readonly TestLogger<OutboxPump> _log = new();

    private OutboxPump Pump() => new(_store, _publisher, _options, new FakeClock(new DateTime(2026, 11, 5, 10, 0, 0, DateTimeKind.Utc)), _log);

    [Fact]
    public async Task An_empty_outbox_does_nothing_and_claims_at_most_one_batch()
    {
        var result = await Pump().RunOnceAsync(default);

        result.Should().Be(new OutboxPassResult(0, 0, false));
        _publisher.Sent.Should().BeEmpty();
        _store.LastBatchSize.Should().Be(3);
        _store.LastClaim!.Disposed.Should().BeTrue("the claim is always released");
        _store.LastClaim.Commits.Should().Be(0, "nothing was marked, so there is nothing to commit");
    }

    [Fact]
    public async Task Every_claimed_row_is_published_in_order_marked_and_committed()
    {
        var rows = new[] { FakeOutboxStore.Row("purchasing.pr.submitted"), FakeOutboxStore.Row("purchasing.pr.approved") };
        _store.Rows.AddRange(rows);

        var result = await Pump().RunOnceAsync(default);

        result.Should().Be(new OutboxPassResult(2, 2, false));
        _publisher.Sent.Select(m => m.EventId).Should().Equal(rows[0].Id, rows[1].Id);
        _store.LastClaim!.Published.Should().Equal(rows[0].Id, rows[1].Id);
        _store.LastClaim.Commits.Should().Be(1);
        _store.LastClaim.Failed.Should().BeEmpty();
    }

    [Fact]
    public async Task The_published_message_carries_the_whole_outbox_row()
    {
        var row = FakeOutboxStore.Row("inventory.product.created", """{"a":1}""");
        _store.Rows.Add(row);

        await Pump().RunOnceAsync(default);

        var sent = _publisher.Sent.Single();
        sent.EventId.Should().Be(row.Id);
        sent.RoutingKey.Should().Be("inventory.product.created");
        sent.PayloadJson.Should().Be("""{"a":1}""");
        sent.CorrelationId.Should().Be(row.CorrelationId);
        sent.OccurredAtUtc.Should().Be(row.CreatedAtUtc);
    }

    [Fact]
    public async Task A_batch_is_never_bigger_than_the_configured_size()
    {
        for (var i = 0; i < 5; i++) _store.Rows.Add(FakeOutboxStore.Row());

        var result = await Pump().RunOnceAsync(default);

        result.Claimed.Should().Be(3);
        _publisher.Sent.Should().HaveCount(3);
    }

    [Fact]
    public async Task The_first_failure_stops_the_pass_and_leaves_the_rest_untouched()
    {
        var rows = new[] { FakeOutboxStore.Row(), FakeOutboxStore.Row(), FakeOutboxStore.Row() };
        _store.Rows.AddRange(rows);
        _publisher.FailWhen = m => m.EventId == rows[1].Id ? new InvalidOperationException("broker unreachable") : null;

        var result = await Pump().RunOnceAsync(default);

        result.Should().Be(new OutboxPassResult(3, 1, true));
        _store.LastClaim!.Published.Should().Equal(rows[0].Id);
        _store.LastClaim.Failed.Should().ContainKey(rows[1].Id);
        _store.LastClaim.Failed[rows[1].Id].Should().Be("broker unreachable");
        _store.LastClaim.Published.Should().NotContain(rows[2].Id, "the pass stopped: row 3 was never tried");
        _store.LastClaim.Failed.Should().NotContainKey(rows[2].Id);
        _store.LastClaim.Commits.Should().Be(1, "what succeeded before the failure must be kept");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Error != null);
    }

    [Fact]
    public async Task A_long_error_is_cut_to_what_the_column_can_hold()
    {
        _options.MaxErrorLength = 20;
        var row = FakeOutboxStore.Row();
        _store.Rows.Add(row);
        _publisher.FailWhen = _ => new InvalidOperationException(new string('x', 500));

        await Pump().RunOnceAsync(default);

        _store.LastClaim!.Failed[row.Id].Should().HaveLength(20);
    }

    [Fact]
    public async Task Shutting_down_mid_batch_keeps_the_marks_made_so_far_and_does_not_count_as_a_failure()
    {
        var rows = new[] { FakeOutboxStore.Row(), FakeOutboxStore.Row(), FakeOutboxStore.Row() };
        _store.Rows.AddRange(rows);
        using var cts = new CancellationTokenSource();
        _publisher.OnSend = m => { if (m.EventId == rows[0].Id) cts.Cancel(); };
        _publisher.FailWhen = m => m.EventId == rows[1].Id ? new OperationCanceledException(cts.Token) : null;

        var result = await Pump().RunOnceAsync(cts.Token);

        result.Failed.Should().BeFalse();
        result.Published.Should().Be(1);
        _store.LastClaim!.Published.Should().Equal(rows[0].Id);
        _store.LastClaim.Failed.Should().BeEmpty("a shutdown is not the broker's fault");
        _store.LastClaim.Commits.Should().Be(1);
    }

    // ── what the dispatcher does between passes ──

    [Fact]
    public void After_a_failed_pass_it_backs_off()
    {
        OutboxDispatchPolicy.NextDelay(new OutboxPassResult(3, 1, true), new OutboxOptions { FailureDelaySeconds = 7 })
            .Should().Be(TimeSpan.FromSeconds(7));
    }

    [Fact]
    public void After_a_full_batch_it_goes_straight_back_for_more()
    {
        OutboxDispatchPolicy.NextDelay(new OutboxPassResult(50, 50, false), new OutboxOptions { BatchSize = 50 }).Should().Be(TimeSpan.Zero);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    public void After_a_quiet_or_partial_pass_it_polls_at_the_normal_interval(int claimed)
    {
        OutboxDispatchPolicy.NextDelay(new OutboxPassResult(claimed, claimed, false), new OutboxOptions { BatchSize = 50, PollIntervalMilliseconds = 250 })
            .Should().Be(TimeSpan.FromMilliseconds(250));
    }
}

public class OutboxMaintenanceTests
{
    private readonly FakeOutboxStore _store = new();
    private readonly TestLogger<OutboxMaintenance> _log = new();
    private readonly DateTime _now = new(2026, 11, 10, 3, 0, 0, DateTimeKind.Utc);

    private OutboxMaintenance Maintenance(int retentionDays = 7) =>
        new(_store, new OutboxOptions { RetentionDays = retentionDays }, new FakeClock(_now), _log);

    [Fact]
    public async Task Rows_older_than_the_retention_period_are_purged()
    {
        _store.PurgeReturns = new PurgeResult(4, 9);

        var result = await Maintenance(7).RunAsync(default);

        _store.LastPurgeCutoff.Should().Be(_now.AddDays(-7));
        result.Should().Be(new PurgeResult(4, 9));
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information && e.Message.Contains("4 outbox rows") && e.Message.Contains("9 idempotency markers"));
    }

    [Fact]
    public async Task A_pass_that_removed_nothing_stays_quiet()
    {
        await Maintenance().RunAsync(default);

        _log.Entries.Should().BeEmpty();
    }
}