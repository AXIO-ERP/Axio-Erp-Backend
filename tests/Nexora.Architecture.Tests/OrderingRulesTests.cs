using System.Reflection;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using NetArchTest.Rules;

using Nexora.Application;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Domain.Purchasing;
using Nexora.Infrastructure;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Inventory;
using Nexora.Infrastructure.Persistence.Purchasing;

namespace Nexora.Architecture.Tests;

/// <summary>
/// Week 5 rules. Ordering is the first place where ONE business action (a goods receipt) changes two modules, so these tests guard
/// the two things that make that safe: the documents can only be created through the rules that protect them, and the transaction that
/// spans Purchasing and Inventory is used by command handlers only and is wired the way <c>CrossModuleTransaction</c> assumes.
/// </summary>
public class OrderingRulesTests
{
    private static readonly Assembly DomainAsm = typeof(PurchaseOrder).Assembly;
    private static readonly Assembly ApplicationAsm = typeof(Nexora.Application.DependencyInjection).Assembly;

    private static readonly Type[] OrderingDocuments =
    [
        typeof(PurchaseOrder), typeof(PurchaseOrderLine),
        typeof(GoodsReceipt), typeof(GoodsReceiptLine), typeof(GoodsReceiptLineSerial),
        typeof(SupplierInvoice), typeof(SupplierInvoiceLine)
    ];

    // ── The documents protect themselves ─────────────────────────────────────────────────────────────

    [Fact]
    public void The_ordering_documents_change_state_only_through_their_methods()
    {
        var settable = OrderingDocuments
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod is { IsPublic: true })
                .Select(p => $"{t.Name}.{p.Name}"))
            .ToList();

        settable.Should().BeEmpty("quantities, statuses and totals change only through Receive/Cancel/MarkPaid/Dispute, which enforce the rules");
    }

    [Fact]
    public void A_goods_receipt_exists_only_because_PurchaseOrder_Receive_created_it()
    {
        // The receipt, its lines and its serial rows are built by the order, which has just checked the quantities against its own lines.
        // A public constructor or factory would let any handler write a receipt that skipped GR_EXCEEDS_ORDERED and the roll-up.
        var publicWays = new[] { typeof(GoodsReceipt), typeof(GoodsReceiptLine), typeof(GoodsReceiptLineSerial) }
            .SelectMany(t => t.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Select(c => $"new {t.Name}(...)")
                .Concat(t.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.ReturnType == t).Select(m => $"{t.Name}.{m.Name}(...)")))
            .ToList();

        publicWays.Should().BeEmpty();
        typeof(PurchaseOrder).GetMethod(nameof(PurchaseOrder.Receive))!.ReturnType.Should().Be(typeof(GoodsReceipt));
    }

    [Fact]
    public void Orders_and_invoices_are_created_only_through_their_named_factories()
    {
        // PurchaseOrder.Issue(request, supplier, ...) checks "approved request, active supplier"; SupplierInvoice.Record(order, ...) checks
        // "the order has a receipt". Neither document can be constructed around those checks.
        foreach (var type in new[] { typeof(PurchaseOrder), typeof(SupplierInvoice) })
            type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty($"{type.Name} has a factory that enforces its creation rules");

        typeof(PurchaseOrder).GetMethod(nameof(PurchaseOrder.Issue), BindingFlags.Public | BindingFlags.Static).Should().NotBeNull();
        typeof(SupplierInvoice).GetMethod(nameof(SupplierInvoice.Record), BindingFlags.Public | BindingFlags.Static).Should().NotBeNull();
    }

    // ── The modules stay apart ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void Purchasing_domain_knows_nothing_about_Inventory_domain()
    {
        // Receipt lines carry a ProductId, a BatchId, SerialNumberIds: plain Guids. The stock rules live in Inventory.
        var result = Types.InAssembly(DomainAsm).That().ResideInNamespaceStartingWith("Nexora.Domain.Purchasing")
            .ShouldNot().HaveDependencyOn("Nexora.Domain.Inventory").GetResult();

        result.IsSuccessful.Should().BeTrue("Offenders: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Purchasing_application_uses_Inventory_only_through_the_published_abstractions()
    {
        // IStockService, IProductLookup and IWarehouseLookup (+ the shared Failures helper) are the contract; Services/Commands/Queries/Domain are not.
        var result = Types.InAssembly(ApplicationAsm).That().ResideInNamespaceStartingWith("Nexora.Application.Purchasing")
            .ShouldNot().HaveDependencyOnAny("Nexora.Domain.Inventory", "Nexora.Application.Inventory.Services",
                "Nexora.Application.Inventory.Commands", "Nexora.Application.Inventory.Queries").GetResult();

        result.IsSuccessful.Should().BeTrue("Offenders: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void Inventory_never_learns_what_a_purchase_order_is()
    {
        // A stock movement records ReferenceType = "GoodsReceipt" and a ReferenceId: two plain values, no dependency on Purchasing.
        var domain = Types.InAssembly(DomainAsm).That().ResideInNamespaceStartingWith("Nexora.Domain.Inventory")
            .ShouldNot().HaveDependencyOn("Nexora.Domain.Purchasing").GetResult();
        var application = Types.InAssembly(ApplicationAsm).That().ResideInNamespaceStartingWith("Nexora.Application.Inventory")
            .ShouldNot().HaveDependencyOnAny("Nexora.Domain.Purchasing", "Nexora.Application.Purchasing").GetResult();

        domain.IsSuccessful.Should().BeTrue("Offenders: " + string.Join(", ", domain.FailingTypeNames ?? []));
        application.IsSuccessful.Should().BeTrue("Offenders: " + string.Join(", ", application.FailingTypeNames ?? []));
    }

    // ── The cross-module transaction ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Only_command_handlers_open_a_cross_module_transaction()
    {
        // Reading never needs one, and a handler that saves a single module has the module's own SaveChanges. Anything else that asks
        // for ICrossModuleTransaction is a sign the boundary is being crossed from the wrong place.
        var users = ApplicationAsm.GetTypes()
            .Where(t => t != typeof(ICrossModuleTransaction))
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(ICrossModuleTransaction))))
            .ToList();

        users.Should().NotBeEmpty("RecordGoodsReceiptCommandHandler is the Week 5 use case");
        users.Select(t => t.Name).Should().OnlyContain(n => n.EndsWith("CommandHandler"));
        users.Select(t => t.Namespace).Should().OnlyContain(n => n!.EndsWith(".Commands"));
    }

    [Fact]
    public void Every_handler_that_goes_through_the_cross_module_transaction_is_retried_on_a_lost_race()
    {
        // The goods receipt is exactly the use case where two people hit one RowVersion; the retry behaviour reads this attribute from the command.
        var commands = ApplicationAsm.GetTypes()
            .Where(t => t.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType == typeof(ICrossModuleTransaction))))
            .Select(handler => handler.GetInterfaces().Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(MediatR.IRequestHandler<,>)).GenericTypeArguments[0])
            .ToList();

        commands.Should().NotBeEmpty();
        commands.Where(c => c.GetCustomAttribute<RetryOnConcurrencyAttribute>() is null).Select(c => c.Name).Should().BeEmpty();
    }

    [Fact]
    public void Purchasing_and_Inventory_share_one_connection_per_scope_and_never_across_scopes()
    {
        // CrossModuleTransaction enlists both contexts in ONE SQL transaction, which is possible only on ONE connection (no MSDTC on Linux).
        using var provider = BuildProvider();

        using var first = provider.CreateScope();
        var firstContexts = first.ServiceProvider.GetServices<ModuleDbContext>().ToList();
        firstContexts.Select(c => c.GetType()).Should().Equal(new[] { typeof(PurchasingDbContext), typeof(InventoryDbContext) },
            "the contexts are saved in registration order: Purchasing first (it holds the order), then Inventory");
        firstContexts.Select(c => c.Database.GetDbConnection()).Distinct().Should().HaveCount(1, "one scope, one connection");

        using var second = provider.CreateScope();
        var secondConnection = second.ServiceProvider.GetServices<ModuleDbContext>().First().Database.GetDbConnection();
        secondConnection.Should().NotBeSameAs(firstContexts[0].Database.GetDbConnection(), "two requests must never share a connection or a transaction");
    }

    [Fact]
    public void The_repositories_and_the_transaction_see_the_same_context_instances()
    {
        // A handler loads and changes entities through repositories; the transaction saves the contexts. If these were different instances,
        // the transaction would save nothing.
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<IPurchasingUnitOfWork>().Should().BeSameAs(sp.GetRequiredService<PurchasingDbContext>());
        sp.GetServices<ModuleDbContext>().OfType<PurchasingDbContext>().Single().Should().BeSameAs(sp.GetRequiredService<PurchasingDbContext>());
        sp.GetServices<ModuleDbContext>().OfType<InventoryDbContext>().Single().Should().BeSameAs(sp.GetRequiredService<InventoryDbContext>());
    }

    [Fact]
    public void Both_contexts_are_discarded_when_a_command_is_retried()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var discardable = scope.ServiceProvider.GetServices<IDiscardableUnitOfWork>().ToList();

        discardable.OfType<PurchasingDbContext>().Should().HaveCount(1);
        discardable.OfType<InventoryDbContext>().Should().HaveCount(1);
        scope.ServiceProvider.GetRequiredService<ICrossModuleTransaction>().Should().NotBeNull();
    }

    [Fact]
    public void Every_Ordering_use_case_and_query_can_be_built_by_the_container()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var types = ApplicationAsm.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && t.Namespace?.StartsWith("Nexora.Application.Purchasing") == true)
            .SelectMany(t => t.GetInterfaces().Where(i => i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(MediatR.IRequestHandler<,>))))
            .ToList();

        types.Should().NotBeEmpty();
        foreach (var handler in types)
            scope.ServiceProvider.Invoking(sp => sp.GetRequiredService(handler)).Should().NotThrow($"{handler.GenericTypeArguments[0].Name} must be resolvable");

        scope.ServiceProvider.GetRequiredService<IPurchasingDocumentNumbers>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<Nexora.Application.Inventory.Abstractions.IWarehouseLookup>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<Nexora.Application.Common.Messaging.Integration.IntegrationEventCatalog>().RoutingKeys
            .Should().Contain(new[] { "purchasing.po.created", "purchasing.gr.received", "purchasing.invoice.recorded" });
    }

    private static ServiceProvider BuildProvider()
    {
        // Nothing here connects: the contexts are built with a connection object that has never been opened.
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

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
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