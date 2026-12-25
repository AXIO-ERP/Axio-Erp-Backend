using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Nexora.Application.Audit;
using Nexora.Application.Common.Concurrency;
using Nexora.Application.Common.Interfaces;
using Nexora.Application.Identity;
using Nexora.Application.Identity.Abstractions;
using Nexora.Application.Inventory.Abstractions;
using Nexora.Application.Purchasing.Abstractions;
using Nexora.Infrastructure.Caching;
using Nexora.Infrastructure.Identity;
using Nexora.Infrastructure.Persistence.Common;
using Nexora.Infrastructure.Persistence.Identity;
using Nexora.Infrastructure.Persistence.Identity.Queries;
using Nexora.Infrastructure.Persistence.Identity.Repositories;
using Nexora.Infrastructure.Persistence.Inventory;
using Nexora.Infrastructure.Persistence.Inventory.Queries;
using Nexora.Infrastructure.Persistence.Inventory.Repositories;
using Nexora.Infrastructure.Persistence.Platform;
using Nexora.Infrastructure.Persistence.Purchasing;
using Nexora.Infrastructure.Persistence.Purchasing.Queries;
using Nexora.Infrastructure.Persistence.Purchasing.Repositories;

using StackExchange.Redis;

namespace Nexora.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:Default is not configured. Run: dotnet user-secrets set \"ConnectionStrings:Default\" \"...\"");

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddScoped<AuditTrail>();                                  // the audit-row builder every module context uses
        services.AddScoped<OutboxWriter>();                                // Week 4: the outbox-row builder every module context uses

        // ── One connection per request for the modules that can share a transaction (Week 5) ────────────
        // A goods receipt saves Purchasing and Inventory in ONE transaction, and a transaction belongs to ONE connection. So both
        // contexts are configured on the same scoped SqlConnection instead of each opening its own from the connection string.
        // EF opens it when it needs it and closes it again; CrossModuleTransaction keeps it open for the length of a transaction.
        services.AddScoped(_ => new SharedSqlConnection(connectionString));


        // ── Inventory module (Week 1: warehouses) ───────────────────────────
        services.AddDbContext<InventoryDbContext>((sp, options) => options.UseSqlServer(sp.GetRequiredService<SharedSqlConnection>().Connection, sql =>
        {
            sql.MigrationsHistoryTable("__EFMigrationsHistory", InventoryDbContext.Schema);
            sql.EnableRetryOnFailure();                      // transient SQL errors (§26.2)
        }));
        services.AddScoped<IInventoryUnitOfWork>(sp => sp.GetRequiredService<InventoryDbContext>());
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        services.AddScoped<IWarehouseQueries, WarehouseQueries>();

        // ── Inventory module (Week 3): catalog + stock ──────────────────────
        // The SAME InventoryDbContext instance (one per request) is also the unit of work that ConcurrencyRetryBehavior may discard.
        services.AddScoped<IDiscardableUnitOfWork>(sp => sp.GetRequiredService<InventoryDbContext>());
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IBatchRepository, BatchRepository>();
        services.AddScoped<ISerialNumberRepository, SerialNumberRepository>();
        services.AddScoped<IStockItemRepository, StockItemRepository>();
        services.AddScoped<IStockMovementRepository, StockMovementRepository>();
        services.AddScoped<IStockAdjustmentRepository, StockAdjustmentRepository>();
        services.AddScoped<IStockTransferRepository, StockTransferRepository>();
        services.AddScoped<IStockLedgerQueries, StockLedgerQueries>();
        services.AddScoped<ICategoryQueries, CategoryQueries>();
        services.AddScoped<IProductQueries, ProductQueries>();
        services.AddScoped<IStockQueries, StockQueries>();
        services.AddScoped<IProductLookup, ProductLookup>();               // Week 4: Inventory's read contract for other modules
        services.AddScoped<IWarehouseLookup, WarehouseLookup>();             // Week 5: Inventory's read contract for other modules

        // ── Purchasing module (Week 4): suppliers + purchase requests ───────
        // Retry-on-failure is fine here: SaveChangesPipeline's explicit transaction is only used for audited rows with
        // database-generated keys, and nothing in Purchasing has one (every key is a client-generated GUID).
        services.AddDbContext<PurchasingDbContext>((sp, options) => options.UseSqlServer(sp.GetRequiredService<SharedSqlConnection>().Connection, sql =>
        {
            sql.MigrationsHistoryTable("__EFMigrationsHistory", PurchasingDbContext.Schema);
            sql.EnableRetryOnFailure();
        }));
        services.AddScoped<IPurchasingUnitOfWork>(sp => sp.GetRequiredService<PurchasingDbContext>());
        services.AddScoped<IDiscardableUnitOfWork>(sp => sp.GetRequiredService<PurchasingDbContext>());
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<IPurchaseRequestRepository, PurchaseRequestRepository>();
        services.AddScoped<IPurchaseRequestNumberGenerator, PurchaseRequestNumberGenerator>();
        services.AddScoped<ISupplierQueries, SupplierQueries>();
        services.AddScoped<IPurchaseRequestQueries, PurchaseRequestQueries>();
        // ── Purchasing module (Week 5): orders, goods receipts, supplier invoices ───────────────────────
        services.AddScoped<IPurchaseOrderRepository, PurchaseOrderRepository>();
        services.AddScoped<IGoodsReceiptRepository, GoodsReceiptRepository>();
        services.AddScoped<ISupplierInvoiceRepository, SupplierInvoiceRepository>();
        services.AddScoped<IPurchasingDocumentNumbers, PurchasingDocumentNumbers>();
        services.AddScoped<IPurchaseOrderQueries, PurchaseOrderQueries>();
        services.AddScoped<IGoodsReceiptQueries, GoodsReceiptQueries>();
        services.AddScoped<ISupplierInvoiceQueries, SupplierInvoiceQueries>();


        // 🟧 The one place where two module contexts share ONE transaction. The ORDER of these registrations is the order the contexts
        // are saved in (Purchasing, then Inventory); a module that joins later (Sales, Week 7) adds its line here.
        services.AddScoped<ModuleDbContext>(sp => sp.GetRequiredService<PurchasingDbContext>());
        services.AddScoped<ModuleDbContext>(sp => sp.GetRequiredService<InventoryDbContext>());
        services.AddScoped<ICrossModuleTransaction, CrossModuleTransaction>();


        // ── Platform (audit.AuditLogs, messaging.OutboxMessages, messaging.ProcessedMessages) ──
        services.AddDbContext<PlatformDbContext>(options => options.UseSqlServer(connectionString, sql =>
        {
            sql.MigrationsHistoryTable("__EFMigrationsHistory", PlatformDbContext.Schema);
            sql.EnableRetryOnFailure();
        }));
        services.AddScoped<IAuditLogQueries, AuditLogQueries>();

        // ── Identity module (Week 2) ────────────────────────────────────────
        // NO EnableRetryOnFailure here, on purpose: SaveChangesPipeline opens an explicit transaction when it audits a
        // new Role or Permission, and EF forbids explicit transactions together with a retrying execution strategy.
        services.AddDbContext<AppIdentityDbContext>(options => options.UseSqlServer(connectionString, sql =>
            sql.MigrationsHistoryTable("__EFMigrationsHistory", AppIdentityDbContext.Schema)));
        services.AddScoped<IIdentityUnitOfWork>(sp => sp.GetRequiredService<AppIdentityDbContext>());

        // Identity manages users and credentials ONLY (design 4.3). Roles and permissions are Nexora's own tables.
        services.AddIdentityCore<ApplicationUser>(o =>
            {
                // Design 13.2: length >= 10 and mixed character classes. Configured here, not hand-rolled.
                o.Password.RequiredLength = 10;
                o.Password.RequireDigit = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireUppercase = true;
                o.Password.RequireNonAlphanumeric = true;

                // Design 31.1 says "N failed attempts" without fixing N: 5 attempts / 15 minutes is a recommended choice.
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

                o.User.RequireUniqueEmail = true;
            })
            .AddEntityFrameworkStores<AppIdentityDbContext>();

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IPermissionRepository, PermissionRepository>();
        services.AddScoped<IUserPermissionExceptionRepository, UserPermissionExceptionRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IIdentityQueries, IdentityQueries>();
        services.AddScoped<IPermissionChecker, PermissionChecker>();

        var auth = configuration.GetSection("Auth").Get<AuthSettings>() ?? new AuthSettings();
        services.AddSingleton(auth);

        var jwt = configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
        if (jwt.SigningKey.Length < 32)
            throw new InvalidOperationException(
                "Jwt:SigningKey must be at least 32 characters. Run: dotnet user-secrets set \"Jwt:SigningKey\" \"<random 48+ characters>\"");
        services.AddSingleton(jwt);
        services.AddSingleton<ITokenService, TokenService>();

        // ── Redis cache (Day 5). No connection string = no cache: everything still works, just slower. ──
        var redisConnection = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redisConnection))
        {
            services.AddSingleton<IConnectionMultiplexer>(_ =>
            {
                var options = ConfigurationOptions.Parse(redisConnection);   // accepts "localhost:6379" and full option strings
                options.AbortOnConnectFail = false;      // start even when Redis is down, and keep reconnecting in the background
                options.ConnectTimeout = 1000;
                options.SyncTimeout = 500;
                options.AsyncTimeout = 500;              // a dead Redis must cost milliseconds, not seconds, per request
                return ConnectionMultiplexer.Connect(options);
            });
            services.AddSingleton<ICacheService, RedisCacheService>();
        }
        else
        {
            services.AddSingleton<ICacheService, NullCacheService>();
        }

        // Placeholder until the HR module (Week 8) owns the Employee ↔ User link. TryAdd = "only if nobody registered one already".
        services.TryAddScoped<IEmployeeIdResolver, NullEmployeeIdResolver>();

        services.AddSingleton(configuration.GetSection("Seeding").Get<SeedingOptions>() ?? new SeedingOptions());
        services.AddScoped<IdentityDataSeeder>();

        return services;
    }

    /// <summary>Runs the idempotent identity seeder. Call it after migrations, from Program.cs (dev) or the test factory.</summary>
    public static async Task SeedIdentityAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDataSeeder>().SeedAsync(ct);
    }
}