using System.Threading.RateLimiting;

using Asp.Versioning;

using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;

using Nexora.Api.Auth;
using Nexora.Api.Common;
using Nexora.Api.Middleware;
using Nexora.Application;
using Nexora.Application.Common.Interfaces;
using Nexora.Infrastructure;

using Serilog;
using Serilog.Events;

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
    builder.Services.Configure<RefreshCookieSettings>(builder.Configuration.GetSection("RefreshCookie"));
    builder.Services.AddSingleton<RefreshCookie>();

    // ── Authentication + authorization (Week 2) ──────────────────────────────
    builder.Services.AddNexoraAuth(builder.Configuration);

    // Brute-force protection on login (design 31.1). In-memory per instance for now;
    // 🟧 the design's Redis-backed counters arrive with horizontal scaling (Week 7 / 12).
    var loginPermits = builder.Configuration.GetValue("RateLimiting:LoginPermitPerMinute", 10);
    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPermits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        o.OnRejected = (context, _) => new ValueTask(ApiResponseWriter.WriteAsync(context.HttpContext,
            StatusCodes.Status429TooManyRequests, "RATE_LIMITED", "Too many requests. Try again in a minute."));
    });

    // Trust X-Forwarded-* only from known proxies. Default = loopback only; Week 12 adds the nginx network.
    builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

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
    builder.Services.AddSwaggerGen(o =>
    {
        o.SwaggerDoc("v1", new OpenApiInfo { Title = "Nexora API", Version = "v1" });
        o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Paste the accessToken returned by POST /api/v1/auth/login."
        });
        o.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
        });
    });

    // ── Health checks (liveness vs readiness, design §32) ────────────────────
    var connectionString = builder.Configuration.GetConnectionString("Default")!;
    var health = builder.Services.AddHealthChecks()
        .AddCheck("self", () => HealthCheckResult.Healthy(), tags: ["live"])
        .AddSqlServer(connectionString, name: "sqlserver", tags: ["ready"]);

    // Redis is a cache, not the source of truth (design 16.2): when it is down the API is Degraded (still HTTP 200), not Unhealthy.
    var redisConnection = builder.Configuration.GetConnectionString("Redis");
    if (!string.IsNullOrWhiteSpace(redisConnection))
        health.AddRedis(redisConnection, name: "redis", failureStatus: HealthStatus.Degraded, tags: ["ready"]);

    var app = builder.Build();

    // ── Pipeline (order matters) ─────────────────────────────────────────────
    app.UseForwardedHeaders();                       // first: everything after sees the real client IP and scheme
    app.UseMiddleware<CorrelationIdMiddleware>();
    app.UseSerilogRequestLogging(o => o.GetLevel = (ctx, _, ex) =>
        ctx.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose
        : ex is not null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
        : LogEventLevel.Information);
    app.UseExceptionHandler();                       // inside request logging, so the logged status is the real one

    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI(o => o.SwaggerEndpoint("/swagger/v1/swagger.json", "Nexora API v1"));
    }

    // TLS terminates at the reverse proxy in deployed environments (design §3.1), so no HTTPS redirect here.
    app.UseRateLimiter();
    app.UseAuthentication();                         // who are you?   (reads the JWT)
    app.UseAuthorization();                          // may you?       (runs the policies)

    app.MapControllers();
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") }).AllowAnonymous();
    app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = r => r.Tags.Contains("ready") }).AllowAnonymous();

    // Development convenience: create permissions, built-in roles and demo users. Tests call the same seeder explicitly.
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