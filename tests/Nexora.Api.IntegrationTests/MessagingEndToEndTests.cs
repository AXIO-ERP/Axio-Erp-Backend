using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Nexora.Application.Common.Messaging.Consuming;
using Nexora.Application.Common.Messaging.Integration;
using Nexora.Application.Common.Messaging.Outbox;
using Nexora.Infrastructure.Persistence.Platform;
using Nexora.Worker;

using Testcontainers.RabbitMq;

namespace Nexora.Api.IntegrationTests;

/// <summary>Counts how many times it really ran. A duplicate delivery must NOT raise the count.</summary>
[IntegrationConsumer("test-counting", "purchasing.pr.submitted")]
public sealed class CountingHandler : IIntegrationEventHandler
{
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> Runs = new();
    public Task HandleAsync(IntegrationEventMessage message, CancellationToken ct) { Runs.AddOrUpdate(message.EventId, 1, (_, n) => n + 1); return Task.CompletedTask; }
}

/// <summary>Always throws: after the retries the message must land in the error queue.</summary>
[IntegrationConsumer("test-failing", "purchasing.pr.rejected")]
public sealed class FailingHandler : IIntegrationEventHandler
{
    public Task HandleAsync(IntegrationEventMessage message, CancellationToken ct) => throw new InvalidOperationException("this handler always fails (test)");
}

/// <summary>
/// The whole chain with real infrastructure: API writes a row, the Worker's dispatcher publishes it to a real RabbitMQ, the queue delivers it,
/// the consumer runs once, the marker is saved. ⚠ Written for MassTransit 8.x and Testcontainers; NOT run in the tutorial's build environment (no Docker there).
/// </summary>
[Collection("api")]
public sealed class MessagingEndToEndTests(NexoraApiFactory factory) : IAsyncLifetime
{
    private const string User = "nexora", Password = "nexora-test-password";

    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:3-management-alpine")
        .WithUsername(User).WithPassword(Password)
        .WithPortBinding(15672, true)                      // the management API; the builder only binds the AMQP port by default
        .Build();

    private IHost _worker = null!;
    private PurchasingDesk _desk = null!;

    public async Task InitializeAsync()
    {
        await _rabbit.StartAsync();
        _desk = await PurchasingDesk.OpenAsync(factory);

        // Start from a clean outbox: rows other tests left behind would otherwise be published into this test's queues.
        await factory.InScopeAsync(sp => sp.GetRequiredService<PlatformDbContext>().OutboxMessages
            .Where(m => m.ProcessedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ProcessedAtUtc, DateTime.UtcNow)));

        _worker = Host.CreateDefaultBuilder()
            .ConfigureAppConfiguration(c => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = factory.SqlConnectionString,
                ["RabbitMq:Host"] = _rabbit.Hostname,
                ["RabbitMq:Port"] = _rabbit.GetMappedPublicPort(5672).ToString(),
                ["RabbitMq:Username"] = User,
                ["RabbitMq:Password"] = Password,
                ["RabbitMq:RetryIntervalsSeconds:0"] = "1",
                ["RabbitMq:RetryIntervalsSeconds:1"] = "1",
                ["Outbox:PollIntervalMilliseconds"] = "200",
            }))
            .ConfigureServices((ctx, services) =>
            {
                services.AddNexoraWorker(ctx.Configuration);
                services.AddIntegrationEventHandler<CountingHandler>();
                services.AddIntegrationEventHandler<FailingHandler>();
            })
            .Build();
        await _worker.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _worker.StopAsync();
        _worker.Dispose();
        _desk.Dispose();
        await _rabbit.DisposeAsync();
    }

    [Fact]
    public async Task A_submitted_request_travels_from_the_outbox_through_RabbitMQ_to_every_interested_consumer_exactly_once()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();
        var row = (await _desk.OutboxRowsAsync("purchasing.pr.submitted", id)).Single();

        await Eventually(async () => (await _desk.OutboxRowsAsync("purchasing.pr.submitted", id)).Single().ProcessedAtUtc is not null, "the dispatcher marks the row published");
        await Eventually(() => Task.FromResult(CountingHandler.Runs.ContainsKey(row.Id)), "the counting consumer received it");
        await Eventually(async () => await MarkerCountAsync(row.Id) == 2, "both consumers (diagnostics and test-counting) saved their idempotency marker");

        CountingHandler.Runs[row.Id].Should().Be(1);
    }

    [Fact]
    public async Task A_duplicate_delivery_is_recognised_and_the_handler_does_not_run_twice()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();
        var row = (await _desk.OutboxRowsAsync("purchasing.pr.submitted", id)).Single();
        await Eventually(() => Task.FromResult(CountingHandler.Runs.ContainsKey(row.Id)), "first delivery");

        // The crash between "broker confirmed" and "row marked" in miniature: the same message arrives again with the same id.
        var publisher = _worker.Services.GetRequiredService<IIntegrationEventPublisher>();
        await publisher.PublishAsync(new IntegrationEventMessage(row.Id, row.Type, row.CreatedAtUtc, row.CorrelationId, row.PayloadJson), CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(3));

        CountingHandler.Runs[row.Id].Should().Be(1, "the (MessageId, ConsumerName) marker turns the second delivery into a no-op");
    }

    [Fact]
    public async Task A_handler_that_keeps_failing_ends_up_in_the_error_queue_after_its_retries()
    {
        var product = await _desk.NewProductAsync();
        var id = (await _desk.NewRequestAsync(_desk.Clerk.Client, product, submitNow: true)).GetProperty("id").GetGuid();
        await _desk.Manager.Client.PostAsJsonAsync($"/api/v1/purchase-requests/{id}/reject", new { reason = "test" });   // purchasing.pr.rejected is what the failing handler listens to

        await Eventually(async () => await QueueMessagesAsync("q.test-failing.events_error") >= 1, "the failed message reaches the error queue", seconds: 40);
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────

    private async Task<int> MarkerCountAsync(Guid messageId) =>
        await factory.InScopeAsync(sp => sp.GetRequiredService<PlatformDbContext>().ProcessedMessages.CountAsync(p => p.MessageId == messageId));

    /// <summary>Asks the RabbitMQ management API how many messages a queue holds (0 when the queue does not exist yet).</summary>
    private async Task<int> QueueMessagesAsync(string queue)
    {
        using var http = new HttpClient
        {
            BaseAddress = new Uri(
                $"http://{_rabbit.Hostname}:{_rabbit.GetMappedPublicPort(15672)}")
        };

        http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(
                    Encoding.ASCII.GetBytes($"{User}:{Password}")));

        var response = await http.GetAsync(
            "/api/queues/%2F?disable_stats=true&enable_queue_totals=true");

        if (!response.IsSuccessStatusCode)
            return 0;

        var queues = await response.Content.ReadFromJsonAsync<JsonElement>();

        foreach (var item in queues.EnumerateArray())
        {
            if (item.GetProperty("name").GetString() == queue)
            {
                return item.GetProperty("messages").GetInt32();
            }
        }

        return 0;
    }

    private static async Task Eventually(Func<Task<bool>> condition, string what, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(250);
        }
        throw new Xunit.Sdk.XunitException($"Timed out after {seconds} s waiting for: {what}");
    }
}