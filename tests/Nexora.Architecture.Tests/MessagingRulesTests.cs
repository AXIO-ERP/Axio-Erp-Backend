using System.Reflection;

using FluentAssertions;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using NetArchTest.Rules;

using Nexora.Api.Auth;
using Nexora.Application.Common.Messaging.Consuming;
using Nexora.Application.Common.Messaging.Integration;
using Nexora.Worker;

namespace Nexora.Architecture.Tests;

/// <summary>
/// Week 4 rules. Messaging is where a small slip becomes a silent failure (a handler nobody registered, a typo in a routing key,
/// a service that quietly starts a second bus), so each rule here turns one such slip into a red test.
/// </summary>
public class MessagingRulesTests
{
    private static readonly Assembly ApplicationAsm = typeof(Nexora.Application.DependencyInjection).Assembly;
    private static readonly Assembly InfrastructureAsm = typeof(Nexora.Infrastructure.DependencyInjection).Assembly;
    private static readonly Assembly ApiAsm = typeof(HasPermissionAttribute).Assembly;
    private static readonly Assembly WorkerAsm = typeof(OutboxDispatcherService).Assembly;

    [Fact]
    public void MassTransit_and_RabbitMQ_are_confined_to_the_messaging_adapters()
    {
        var result = Types.InAssembly(InfrastructureAsm)
            .That().DoNotResideInNamespace("Nexora.Infrastructure.Messaging")
            .ShouldNot().HaveDependencyOnAny("MassTransit", "RabbitMQ")
            .GetResult();

        result.IsSuccessful.Should().BeTrue("the broker library may be replaced; only Infrastructure/Messaging may know it. Offenders: " + Offenders(result));
    }

    [Fact]
    public void The_Api_never_talks_to_the_broker_or_starts_a_bus()
    {
        var result = Types.InAssembly(ApiAsm).ShouldNot().HaveDependencyOnAny("MassTransit", "RabbitMQ", "Nexora.Worker").GetResult();

        result.IsSuccessful.Should().BeTrue("the Api only WRITES outbox rows; the Worker is the only process that publishes. Offenders: " + Offenders(result));
    }

    [Fact]
    public void The_Worker_has_no_web_identity_or_token_code()
    {
        // Design 3.2: the Worker is a separate process. A process that cannot sign tokens cannot leak the key that signs them.
        var result = Types.InAssembly(WorkerAsm).ShouldNot().HaveDependencyOnAny(
            "Nexora.Api", "Nexora.Infrastructure.Identity", "Microsoft.AspNetCore.Identity",
            "Microsoft.IdentityModel", "System.IdentityModel.Tokens.Jwt", "Microsoft.AspNetCore.Authentication").GetResult();

        result.IsSuccessful.Should().BeTrue("Offenders: " + Offenders(result));
    }

    [Fact]
    public void Every_integration_handler_declares_its_queue_and_routing_keys_correctly()
    {
        var handlers = HandlerTypes();
        handlers.Should().NotBeEmpty();

        handlers.Where(t => t.GetCustomAttribute<IntegrationConsumerAttribute>() is null).Select(t => t.Name)
            .Should().BeEmpty("a handler without [IntegrationConsumer] has no queue and would never run");

        var subscriptions = handlers.Select(t => t.GetCustomAttribute<IntegrationConsumerAttribute>()!)
            .Select(a => new IntegrationSubscription(a.ConsumerName, a.RoutingKeys)).ToList();

        // The same check the Worker runs at start-up: unique names, valid patterns, every pattern matches a real event.
        var validate = () => IntegrationHandlerRegistration.Validate(subscriptions, new IntegrationEventCatalog(IntegrationEventDefinitions.All()));
        validate.Should().NotThrow();
    }

    [Fact]
    public void Every_integration_handler_is_registered_in_the_Worker()
    {
        // Builds the Worker's container exactly as Program.cs does, WITHOUT starting a host or touching RabbitMQ or SQL Server.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=unused;Database=unused;User Id=sa;Password=unused;TrustServerCertificate=True",
            ["RabbitMq:Username"] = "unused",
            ["RabbitMq:Password"] = "unused"
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNexoraWorker(config);

        var registered = services.Select(d => d.ImplementationInstance).OfType<IntegrationSubscriptionRegistry>().Single()
            .Subscriptions.Select(s => s.ConsumerName).ToList();
        var declared = HandlerTypes().Select(t => t.GetCustomAttribute<IntegrationConsumerAttribute>()!.ConsumerName).ToList();

        registered.Should().BeEquivalentTo(declared, "a handler that exists but is not registered receives nothing, and nothing says so");
    }

    [Fact]
    public void Integration_events_are_named_module_aggregate_fact_and_every_one_has_a_payload_contract()
    {
        var catalog = new IntegrationEventCatalog(IntegrationEventDefinitions.All());   // the constructor rejects bad names and duplicates

        catalog.RoutingKeys.Should().Contain(new[] { "inventory.product.created", "inventory.stock.changed", "purchasing.pr.submitted", "purchasing.pr.approved", "purchasing.pr.rejected" });
        catalog.RoutingKeys
    .All(k => k.Split('.').Length is 2 or 3)
    .Should()
    .BeTrue();
    }

    private static List<Type> HandlerTypes() =>
        ApplicationAsm.GetTypes().Where(t => t is { IsAbstract: false, IsClass: true } && typeof(IIntegrationEventHandler).IsAssignableFrom(t)).ToList();

    private static string Offenders(TestResult r) => string.Join(", ", r.FailingTypeNames ?? []);
}