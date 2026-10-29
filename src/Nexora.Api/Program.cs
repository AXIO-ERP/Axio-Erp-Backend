using Asp.Versioning;

using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;

using Nexora.Api.Common;
using Nexora.Api.Middleware;
using Nexora.Application;
using Nexora.Infrastructure;

using Serilog;
using Serilog.Events;

using Nexora.Api.Auth;
using Nexora.Application.Common.Interfaces;


Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();   // only until the host is built

try
{
    var builder = WebApplication.CreateBuilder(args);

    // ── Logging ──────────────────────────────────────────────────────────────
    builder.Host.UseSerilog((context, services, cfg) => cfg
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "Nexora.Api"));

    // ── Layers (composition root) ────────────────────────────────────────────
    builder.Services.AddApplication();
    builder.Services.AddInfrastructure(builder.Configuration);

        // ── Who is calling, and from where (Application asks, the Api answers) ───
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
    builder.Services.AddScoped<IRequestContext, RequestContext>();


    // ── Web ──────────────────────────────────────────────────────────────────
    builder.Services.AddControllers(o =>
    {
        o.Filters.Add<ApiResponseFilter>();
        // FluentValidation is the single source of validation truth, not implicit [Required] on non-nullable types
        o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    });
    builder.Services.Configure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = ApiResponseFactory.InvalidModelState);

    builder.Services.AddApiVersioning(o =>
        {
            o.DefaultApiVersion = new ApiVersion(1, 0);
            o.ApiVersionReader = new UrlSegmentApiVersionReader();
            o.ReportApiVersions = true;
        })
        .AddMvc()
        .AddApiExplorer(o =>
        {
            o.GroupNameFormat = "'v'VVV";
            o.SubstituteApiVersionInUrl = true;
        });

    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddProblemDetails();

    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(o => o.SwaggerDoc("v1", new OpenApiInfo { Title = "Nexora API", Version = "v1" }));

    // ── Health checks (liveness vs readiness, design §32) ────────────────────
    var connectionString = builder.Configuration.GetConnectionString("Default")!;
    builder.Services.AddHealthChecks()
        .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
        .AddSqlServer(connectionString, name: "sqlserver", tags: ["ready"]);

    var app = builder.Build();

    // ── Pipeline (order matters) ─────────────────────────────────────────────
    app.UseMiddleware<CorrelationIdMiddleware>();
    app.UseSerilogRequestLogging(o => o.GetLevel = (ctx, _, ex) =>
        ctx.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Information
        : ex is not null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
        : LogEventLevel.Information);
    app.UseExceptionHandler();                       // inside request logging, so the logged status is the real one

    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI(o => o.SwaggerEndpoint("/swagger/v1/swagger.json", "Nexora API v1"));
    }

    // TLS terminates at the reverse proxy in deployed environments (design §3.1), so no HTTPS redirect here.
    // Week 2: app.UseAuthentication(); app.UseAuthorization();

    app.MapControllers();
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });
    app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") });

    // Development convenience: create permissions, built-in roles and demo users (idempotent).
    if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Seeding:Enabled"))
        await app.Services.SeedIdentityAsync();


    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)   // HostAbortedException is thrown by dotnet-ef and test hosts
{
    Log.Fatal(ex, "Nexora.Api terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program { }                             // lets WebApplicationFactory<Program> see the entry point