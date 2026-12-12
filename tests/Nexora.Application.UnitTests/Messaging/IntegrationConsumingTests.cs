using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Nexora.Application.Common.Messaging.Consuming;
using Nexora.Application.Common.Messaging.Integration;

namespace Nexora.Application.UnitTests.Messaging;

/// <summary>Stands in for EfIdempotentExecutor: work first, then the marker. A failing work leaves no marker (so a retry runs it again).</summary>
internal sealed class InMemoryIdempotentExecutor : IIdempotentExecutor
{
    public HashSet<(Guid, string)> Done { get; } = [];

    public async Task<bool> ExecuteOnceAsync(Guid messageId, string consumerName, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        if (Done.Contains((messageId, consumerName))) return false;
        await work(ct);
        Done.Add((messageId, consumerName));
        return true;
    }
}

internal sealed class ScopeProbe : IDisposable
{
    public static int Alive;
    public ScopeProbe() => Alive++;
    public void Dispose() => Alive--;
}

[IntegrationConsumer("recorder", "purchasing.pr.*")]
internal sealed class RecordingHandler(HandlerLog log, ScopeProbe probe) : IIntegrationEventHandler
{
    public ScopeProbe Probe { get; } = probe;
    public Task HandleAsync(IntegrationEventMessage message, CancellationToken ct)
    {
        log.Handled.Add((nameof(RecordingHandler), message.EventId));
        if (log.FailNext) { log.FailNext = false; throw new InvalidOperationException("handler blew up"); }
        return Task.CompletedTask;
    }
}

[IntegrationConsumer("auditor", "#")]
internal sealed class SecondHandler(HandlerLog log) : IIntegrationEventHandler
{
    public Task HandleAsync(IntegrationEventMessage message, CancellationToken ct) { log.Handled.Add((nameof(SecondHandler), message.EventId)); return Task.CompletedTask; }
}

internal sealed class NoAttributeHandler : IIntegrationEventHandler
{
    public Task HandleAsync(IntegrationEventMessage message, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class HandlerLog
{
    public List<(string Handler, Guid Id)> Handled { get; } = [];
    public bool FailNext { get; set; }
}

public class IntegrationEventConsumerTests
{
    private readonly HandlerLog _log = new();
    private readonly InMemoryIdempotentExecutor _executor = new();
    private readonly ServiceProvider _provider;

    private static IntegrationEventMessage Message(Guid? id = null) =>
        new(id ?? Guid.NewGuid(), "purchasing.pr.approved", new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc), null, "{}");

    public IntegrationEventConsumerTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_log);
        services.AddSingleton<IIdempotentExecutor>(_executor);
        services.AddScoped<ScopeProbe>();
        services.AddIntegrationEventHandler<RecordingHandler>();
        services.AddIntegrationEventHandler<SecondHandler>();
        _provider = services.BuildServiceProvider();
        ScopeProbe.Alive = 0;
    }

    private IntegrationEventConsumer Consumer() => new(_provider.GetRequiredService<IServiceScopeFactory>(), new TestLogger<IntegrationEventConsumer>());

    [Fact]
    public async Task A_message_reaches_the_handler_registered_under_that_name()
    {
        var m = Message();

        await Consumer().ConsumeAsync("recorder", m, default);

        _log.Handled.Should().Equal(("RecordingHandler", m.EventId));
    }

    [Fact]
    public async Task A_redelivered_message_is_handled_only_once()
    {
        var m = Message();

        await Consumer().ConsumeAsync("recorder", m, default);
        await Consumer().ConsumeAsync("recorder", m, default);

        _log.Handled.Should().HaveCount(1);
    }

    [Fact]
    public async Task Two_consumers_each_handle_the_same_message_once()
    {
        var m = Message();

        await Consumer().ConsumeAsync("recorder", m, default);
        await Consumer().ConsumeAsync("auditor", m, default);

        _log.Handled.Select(h => h.Handler).Should().BeEquivalentTo(new[] { "RecordingHandler", "SecondHandler" }, "idempotency is per consumer, not per message");
    }

    [Fact]
    public async Task A_failing_handler_lets_the_exception_out_and_leaves_no_marker_so_the_retry_runs_it_again()
    {
        var m = Message();
        _log.FailNext = true;

        var first = () => Consumer().ConsumeAsync("recorder", m, default);
        (await first.Should().ThrowAsync<InvalidOperationException>()).WithMessage("handler blew up");
        _executor.Done.Should().BeEmpty();

        await Consumer().ConsumeAsync("recorder", m, default);       // the retry
        _executor.Done.Should().ContainSingle();
    }

    [Fact]
    public async Task The_scope_is_released_when_the_message_is_done_even_if_the_handler_failed()
    {
        _log.FailNext = true;

        await FluentActions.Invoking(() => Consumer().ConsumeAsync("recorder", Message(), default)).Should().ThrowAsync<InvalidOperationException>();

        ScopeProbe.Alive.Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_consumer_name_is_a_configuration_error_not_a_silent_skip()
    {
        var act = () => Consumer().ConsumeAsync("nobody", Message(), default);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }
}

public class IntegrationHandlerRegistrationTests
{
    private static readonly IntegrationEventCatalog Catalog = new(IntegrationEventDefinitions.All());

    private static IntegrationSubscription Sub(string name, params string[] keys) => new(name, keys);

    [Fact]
    public void Registering_a_handler_remembers_its_subscription_and_queue_name()
    {
        var services = new ServiceCollection();
        services.AddIntegrationEventHandler<RecordingHandler>().AddIntegrationEventHandler<SecondHandler>();

        var registry = services.BuildServiceProvider().GetRequiredService<IntegrationSubscriptionRegistry>();

        registry.Subscriptions.Select(s => s.QueueName).Should().Equal("q.recorder.events", "q.auditor.events");
        registry.Subscriptions[0].RoutingKeys.Should().Equal("purchasing.pr.*");
    }

    [Fact]
    public void A_handler_without_the_attribute_is_refused()
    {
        var act = () => new ServiceCollection().AddIntegrationEventHandler<NoAttributeHandler>();

        act.Should().Throw<InvalidOperationException>().WithMessage("*IntegrationConsumer*");
    }

    [Fact]
    public void A_valid_set_of_subscriptions_passes()
    {
        var act = () => IntegrationHandlerRegistration.Validate(
            [Sub("notifications", "purchasing.#", "inventory.stock.changed"), Sub("diagnostics", "#")], Catalog);

        act.Should().NotThrow();
    }

    [Fact]
    public void A_typo_in_a_routing_key_stops_start_up()
    {
        var act = () => IntegrationHandlerRegistration.Validate([Sub("notifications", "purchasing.pr.aproved")], Catalog);

        act.Should().Throw<InvalidOperationException>().WithMessage("*purchasing.pr.aproved*matches no event*");
    }

    [Fact]
    public void Two_handlers_cannot_share_a_consumer_name()
    {
        var act = () => IntegrationHandlerRegistration.Validate([Sub("same", "#"), Sub("same", "#")], Catalog);

        act.Should().Throw<InvalidOperationException>().WithMessage("*used by two handlers*");
    }

    [Theory]
    [InlineData("Notifications")]
    [InlineData("has space")]
    [InlineData("1abc")]
    [InlineData("")]
    public void A_consumer_name_must_be_a_safe_queue_name(string name)
    {
        var act = () => IntegrationHandlerRegistration.Validate([Sub(name, "#")], Catalog);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Consumer name*");
    }

    [Fact]
    public void A_consumer_must_subscribe_to_something()
    {
        var act = () => IntegrationHandlerRegistration.Validate([Sub("idle")], Catalog);

        act.Should().Throw<InvalidOperationException>().WithMessage("*subscribes to nothing*");
    }

    [Theory]
    [InlineData("purchasing..approved")]
    [InlineData("Purchasing.#")]
    [InlineData("purchasing.pr.appr*")]
    public void A_malformed_pattern_is_refused(string pattern)
    {
        var act = () => IntegrationHandlerRegistration.Validate([Sub("x", pattern)], Catalog);

        act.Should().Throw<InvalidOperationException>().WithMessage("*not a valid routing pattern*");
    }
}

public class TopicMatcherTests
{
    [Theory]
    [InlineData("purchasing.pr.approved", "purchasing.pr.approved", true)]
    [InlineData("purchasing.pr.*", "purchasing.pr.approved", true)]
    [InlineData("purchasing.*.approved", "purchasing.pr.approved", true)]
    [InlineData("*.pr.approved", "purchasing.pr.approved", true)]
    [InlineData("purchasing.#", "purchasing.pr.approved", true)]
    [InlineData("purchasing.#", "purchasing", true)]
    [InlineData("#", "anything.at.all", true)]
    [InlineData("#.approved", "purchasing.pr.approved", true)]
    [InlineData("purchasing.#.approved", "purchasing.pr.approved", true)]
    [InlineData("purchasing.pr.*", "purchasing.pr", false)]
    [InlineData("purchasing.*", "purchasing.pr.approved", false)]
    [InlineData("purchasing.pr.approved", "purchasing.pr.rejected", false)]
    [InlineData("inventory.#", "purchasing.pr.approved", false)]
    [InlineData("purchasing.pr.*", "purchasing.pr.approved.extra", false)]
    public void It_follows_the_rabbitmq_topic_rules(string pattern, string key, bool expected) =>
        TopicMatcher.IsMatch(pattern, key).Should().Be(expected);
}

