using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

using Nexora.Worker;

using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();     // only until the host is built

try
{
    var builder = Host.CreateDefaultBuilder(args)
        .UseSerilog((context, services, cfg) => cfg
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", "Nexora.Worker"))
        .ConfigureServices((context, services) => services.AddNexoraWorker(context.Configuration));

    await builder.Build().RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Nexora.Worker terminated unexpectedly");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

return 0;