using System.Reflection;

using FluentAssertions;

using MediatR;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using NetArchTest.Rules;

using Nexora.Application;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure;

namespace Nexora.Architecture.Tests;

/// <summary>Week 4 Purchasing rules: the approval state machine cannot be bypassed, and modules stay out of each other's tables (design 5.3, 6.1).</summary>
public class PurchasingRulesTests
{
    private static readonly Assembly ApplicationAsm = typeof(Nexora.Application.DependencyInjection).Assembly;
    private static readonly Assembly InfrastructureAsm = typeof(Nexora.Infrastructure.DependencyInjection).Assembly;

    [Fact]
    public void A_purchase_request_changes_state_only_through_its_methods()
    {
        var settable = typeof(PurchaseRequest).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name).ToList();

        settable.Should().BeEmpty("Status, ApprovedByUserId and the lines change only through Submit/Approve/Reject, which enforce the rules");
    }

    [Fact]
    public void Every_Purchasing_query_names_its_permission()
    {
        var queries = ApplicationAsm.GetTypes()
            .Where(t => t.Namespace == "Nexora.Application.Purchasing.Queries")
            .Where(t => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQuery<>)))
            .ToList();

        queries.Should().NotBeEmpty();
        queries.Where(t => t.GetCustomAttribute<RequiresPermissionAttribute>() is null).Select(t => t.Name).Should().BeEmpty();
    }

    [Fact]
    public void Purchasing_reaches_Inventory_only_through_its_published_contract()
    {
        // No cross-module joins and no reaching into another module's aggregates (design 5.3). The contract is IProductLookup.
        var application = Types.InAssembly(ApplicationAsm).That().ResideInNamespaceStartingWith("Nexora.Application.Purchasing")
            .ShouldNot().HaveDependencyOnAny("Nexora.Domain.Inventory", "Nexora.Application.Inventory.Commands", "Nexora.Application.Inventory.Queries").GetResult();
        var infrastructure = Types.InAssembly(InfrastructureAsm).That().ResideInNamespaceStartingWith("Nexora.Infrastructure.Persistence.Purchasing")
            .ShouldNot().HaveDependencyOnAny("Nexora.Infrastructure.Persistence.Inventory", "Nexora.Domain.Inventory").GetResult();

        application.IsSuccessful.Should().BeTrue("Offenders: " + string.Join(", ", application.FailingTypeNames ?? []));
        infrastructure.IsSuccessful.Should().BeTrue("Offenders: " + string.Join(", ", infrastructure.FailingTypeNames ?? []));
    }

    [Fact]
    public void The_container_can_build_every_Purchasing_use_case()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=unused;Database=unused;User Id=sa;Password=unused;TrustServerCertificate=True",
            ["Jwt:SigningKey"] = new string('k', 48)
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<ICurrentUserService, NobodyIsSignedIn>();
        services.AddSingleton<IRequestContext, NoRequestContext>();
        services.AddApplication();
        services.AddInfrastructure(config);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var handlers = ApplicationAsm.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && t.Namespace?.StartsWith("Nexora.Application.Purchasing") == true)
            .SelectMany(t => t.GetInterfaces().Where(i => i.IsGenericType &&
                (i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>) || i.GetGenericTypeDefinition() == typeof(IRequestHandler<>))))
            .ToList();

        handlers.Should().NotBeEmpty();
        foreach (var handler in handlers)
            scope.ServiceProvider.Invoking(sp => sp.GetRequiredService(handler)).Should().NotThrow($"{handler.GenericTypeArguments[0].Name} must be resolvable");

        // The outbox writer and the catalog are what turn a domain event into a row; forgetting either silently publishes nothing.
        scope.ServiceProvider.GetRequiredService<Nexora.Infrastructure.Persistence.Common.OutboxWriter>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<Nexora.Application.Common.Messaging.Integration.IntegrationEventCatalog>().RoutingKeys.Should().Contain("purchasing.pr.approved");
    }

    private sealed class NobodyIsSignedIn : ICurrentUserService
    {
        public Guid? UserId => null;
        public bool IsAuthenticated => false;
        public Guid? EmployeeId => null;
    }

    private sealed class NoRequestContext : IRequestContext
    {
        public string? IpAddress => null;
        public string? UserAgent => null;
        public Guid? CorrelationId => null;
    }
}