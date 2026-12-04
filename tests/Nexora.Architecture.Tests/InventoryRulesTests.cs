using System.Reflection;

using FluentAssertions;

using MediatR;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Application;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Common.Messaging;
using Nexora.Application.Common.Security;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Domain.Inventory;
using Nexora.Infrastructure;

namespace Nexora.Architecture.Tests;

/// <summary>
/// Week 3 rules, written as tests so they survive staff turnover: the ledger is append-only (design 7.4 and 27), nobody sets a
/// stock quantity directly, every query names its permission, and the dependency container can really build the module.
/// </summary>
public class InventoryRulesTests
{
    private static readonly Assembly ApplicationAsm = typeof(Nexora.Application.DependencyInjection).Assembly;
    private static readonly Assembly DomainAsm = typeof(StockItem).Assembly;

    [Fact]
    public void A_stock_movement_cannot_be_changed_once_created()
    {
        var settable = typeof(StockMovement).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true })
            .Select(p => p.Name)
            .ToList();

        settable.Should().BeEmpty("the ledger is append-only: a correction is a NEW movement, never an edit");
    }

    [Fact]
    public void The_movement_repository_can_only_add()
    {
        var methods = typeof(IStockMovementRepository).GetMethods().Select(m => m.Name).ToList();

        // BeEquivalentTo takes a reason; Equal(params ...) would have read the reason text as a SECOND expected method name.
        methods.Should().BeEquivalentTo(new[] { "Add" }, "there is deliberately no Update, Remove or Delete for stock movements");
    }

    [Fact]
    public void Nobody_outside_the_domain_can_assign_a_stock_quantity()
    {
        // OnHand and Reserved change only through Add / Remove / Reserve / ReleaseReservation, which enforce the invariants.
        var settable = typeof(StockItem).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true })
            .Select(p => p.Name)
            .ToList();

        settable.Should().BeEmpty();
    }

    [Fact]
    public void Every_Inventory_query_names_its_permission()
    {
        var queries = ApplicationAsm.GetTypes()
            .Where(t => t.Namespace == "Nexora.Application.Inventory.Queries")
            .Where(t => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQuery<>)))
            .ToList();

        queries.Should().NotBeEmpty();
        queries.Where(t => t.GetCustomAttribute<RequiresPermissionAttribute>() is null).Select(t => t.Name)
            .Should().BeEmpty("a query without [RequiresPermission] would be open to every signed-in user");
    }

    [Fact]
    public void Retry_on_concurrency_is_only_used_on_commands()
    {
        var misplaced = ApplicationAsm.GetTypes()
            .Where(t => t.GetCustomAttribute<RetryOnConcurrencyAttribute>() is not null)
            .Where(t => !t.GetInterfaces().Any(i => i == typeof(ICommand) || (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICommand<>))))
            .Select(t => t.Name)
            .ToList();

        misplaced.Should().BeEmpty("re-running a query is pointless, and re-running anything else is a design smell");
    }

    [Fact]
    public void The_domain_does_not_know_the_database_or_the_web()
    {
        var referenced = DomainAsm.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        referenced.Should().NotContain(n => n.StartsWith("Microsoft.EntityFrameworkCore") || n.StartsWith("Microsoft.AspNetCore"));
    }

    [Fact]
    public void The_application_does_not_know_Entity_Framework()
    {
        var referenced = ApplicationAsm.GetReferencedAssemblies().Select(a => a.Name!).ToList();

        referenced.Should().NotContain(n => n.StartsWith("Microsoft.EntityFrameworkCore"), "the Application talks to ports; Infrastructure owns EF Core");
    }

    [Fact]
    public void The_container_can_build_every_Inventory_use_case()
    {
        // Catches the classic "forgot to register the repository" the moment you run the tests, not on the first request.
        // Building a DbContext never connects to the database, so no SQL Server is needed here.
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Server=unused;Database=unused;User Id=sa;Password=unused;TrustServerCertificate=True",
            ["Jwt:SigningKey"] = new string('k', 48)
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton<ICurrentUserService, NobodyIsSignedIn>();      // the Api supplies the real ones
        services.AddSingleton<IRequestContext, NoRequestContext>();
        services.AddApplication();
        services.AddInfrastructure(config);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        using var scope = provider.CreateScope();

        var handlers = ApplicationAsm.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && t.Namespace?.StartsWith("Nexora.Application.Inventory") == true)
            .SelectMany(t => t.GetInterfaces().Where(i => i.IsGenericType &&
                (i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>) || i.GetGenericTypeDefinition() == typeof(IRequestHandler<>))))
            .ToList();

        handlers.Should().NotBeEmpty();
        foreach (var handler in handlers)
            scope.ServiceProvider.Invoking(sp => sp.GetRequiredService(handler)).Should().NotThrow($"{handler.GenericTypeArguments[0].Name} must be resolvable");

        // The retry behaviour looks for units of work by THIS interface: forgetting its registration silently disables the retry.
        scope.ServiceProvider.GetServices<IDiscardableUnitOfWork>().Should().NotBeEmpty();
        scope.ServiceProvider.GetRequiredService<IStockService>().Should().BeSameAs(scope.ServiceProvider.GetRequiredService<IStockReservationService>(),
            "Purchasing and Sales must reach the SAME stock rules");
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