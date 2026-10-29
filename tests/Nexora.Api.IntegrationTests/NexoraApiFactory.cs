using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Nexora.Infrastructure.Persistence.Inventory;

using Testcontainers.MsSql;

namespace Nexora.Api.IntegrationTests;

public sealed class NexoraApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly MsSqlContainer _sql = new MsSqlBuilder()
        .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
        .Build();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // UseSetting (not ConfigureAppConfiguration): Program.cs reads the connection string eagerly while building.
        builder.UseSetting("ConnectionStrings:Default", _sql.GetConnectionString());

         builder.UseSetting("Jwt:SigningKey", "week-1-tests-only-signing-key-0123456789abcdef");   // ≥ 32 chars

    }

    public async Task InitializeAsync()
    {
        await _sql.StartAsync();                                  // must run before Services is touched

        using var scope = Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync() => await _sql.DisposeAsync();
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<NexoraApiFactory> { }