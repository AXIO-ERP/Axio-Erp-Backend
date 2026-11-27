using System.Text;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

using Nexora.Api.Common;
using Nexora.Infrastructure.Identity;

namespace Nexora.Api.Auth;

public static class AuthenticationSetup
{
    public static IServiceCollection AddNexoraAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var jwt = configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;                       // keep "sub" and "role" as they are in the token
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],  // refuse "alg": "none" and algorithm-confusion tricks
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),               // the default is 5 minutes, a third of our token's life
                    NameClaimType = "name",
                    RoleClaimType = "role"
                };

                options.Events = new JwtBearerEvents
                {
                    // 401: no token, a bad token, or an expired one. Same envelope as every other error.
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();                       // we write the response ourselves
                        var expired = context.AuthenticateFailure is SecurityTokenExpiredException;
                        await ApiResponseWriter.WriteAsync(context.HttpContext, StatusCodes.Status401Unauthorized,
                            expired ? "TOKEN_EXPIRED" : "UNAUTHORIZED",
                            expired ? "The access token has expired." : "Authentication is required.");
                    },

                    // 403: a valid token, but the permission policy said no.
                    OnForbidden = context => ApiResponseWriter.WriteAsync(context.HttpContext, StatusCodes.Status403Forbidden,
                        "FORBIDDEN", "You do not have permission to perform this action.")
                };
            });

        services.AddAuthorization(options =>
        {
            // Secure by default: an endpoint with no attribute at all still requires a signed-in user.
            // Public endpoints (login, refresh, health) opt OUT explicitly with [AllowAnonymous] / .AllowAnonymous().
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        });

        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

        return services;
    }
}