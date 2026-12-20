using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using FluentAssertions;

namespace Nexora.Api.IntegrationTests;

/// <summary>
/// Design 15.4 from the API's side: the business change and its outbox row commit TOGETHER or not at all.
/// No RabbitMQ and no Worker run here, so the rows simply stay in the table where the test can look at them.
/// </summary>
[Collection("api")]
public sealed class OutboxWritingTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private PurchasingDesk _desk = null!;

    public async Task InitializeAsync() => _desk = await PurchasingDesk.OpenAsync(factory);
    public Task DisposeAsync() { _desk.Dispose(); return Task.CompletedTask; }

    [Fact]
    public async Task Submitting_a_request_writes_one_unprocessed_outbox_row_with_the_documented_payload()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true, quantity: 4, cost: 10m)).GetProperty("id").GetGuid();

        var rows = await _desk.OutboxRowsAsync("purchasing.pr.submitted", id);

        var row = rows.Should().ContainSingle().Subject;
        row.ProcessedAtUtc.Should().BeNull("nothing has dispatched it yet");
        row.RetryCount.Should().Be(0);
        row.CorrelationId.Should().NotBeNull("the request's correlation id travels with the event (design 15.1)");

        var payload = JsonDocument.Parse(row.PayloadJson).RootElement;
        payload.GetProperty("purchaseRequestId").GetGuid().Should().Be(id);
        payload.GetProperty("requestedByUserId").GetGuid().Should().Be(_desk.Clerk.UserId);
        payload.GetProperty("lineCount").GetInt32().Should().Be(1);
        payload.GetProperty("estimatedTotal").GetDecimal().Should().Be(40m);
    }

    [Fact]
    public async Task A_draft_publishes_nothing_because_nothing_happened_yet()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product)).GetProperty("id").GetGuid();

        (await _desk.OutboxRowsAsync("purchasing.pr.submitted", id)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_refused_approval_leaves_no_event_behind()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Manager.Client, product, submitNow: true)).GetProperty("id").GetGuid();

        var refused = await PurchasingDesk.ApproveAsync(_desk.Manager.Client, id);       // self-approval: 422

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await _desk.OutboxRowsAsync("purchasing.pr.approved", id)).Should().BeEmpty("the transaction that would have written it never committed");
    }

    [Fact]
    public async Task Approving_and_rejecting_each_write_their_own_event()
    {
        var product = await _desk.NewProductAsync();
        var approvedId = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();
        var rejectedId = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();

        await PurchasingDesk.ApproveAsync(_desk.Manager.Client, approvedId);
        await _desk.Manager.Client.PostAsJsonAsync($"/api/v1/purchase-requests/{rejectedId}/reject", new { reason = "Not needed" });

        var approved = (await _desk.OutboxRowsAsync("purchasing.pr.approved", approvedId)).Should().ContainSingle().Subject;
        JsonDocument.Parse(approved.PayloadJson).RootElement.GetProperty("approvedByUserId").GetGuid().Should().Be(_desk.Manager.UserId);

        var rejected = (await _desk.OutboxRowsAsync("purchasing.pr.rejected", rejectedId)).Should().ContainSingle().Subject;
        var payload = JsonDocument.Parse(rejected.PayloadJson).RootElement;
        payload.GetProperty("rejectedByUserId").GetGuid().Should().Be(_desk.Manager.UserId);
        payload.GetProperty("reason").GetString().Should().Be("Not needed");
    }

    [Fact]
    public async Task Week_3_events_now_reach_the_outbox_too()
    {
        var product = await _desk.NewProductAsync();       // inventory.product.created

        var rows = await _desk.OutboxRowsAsync("inventory.product.created", product);

        rows.Should().ContainSingle("Week 3's ProductCreated is now an integration event; nothing in Week 3's code had to change");
    }
}