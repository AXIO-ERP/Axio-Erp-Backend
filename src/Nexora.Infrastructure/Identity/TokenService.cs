using System.Text;

using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

using Nexora.Application.Identity;
using Nexora.Application.Identity.Abstractions;

namespace Nexora.Infrastructure.Identity;

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "nexora-api";
    public string Audience { get; set; } = "nexora-clients";
    public string SigningKey { get; set; } = "";             // from user-secrets / environment, never from source control
}

internal sealed class TokenService(JwtOptions jwt, AuthSettings settings, TimeProvider clock) : ITokenService
{
    private readonly SigningCredentials _credentials =
        new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)), SecurityAlgorithms.HmacSha256);

    private readonly JsonWebTokenHandler _handler = new();

    public AccessTokenResult CreateAccessToken(AccessTokenRequest request)
    {
        var user = request.User;
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now + settings.AccessTokenLifetime;

        // Roles and scopes travel in the token; the full permission list does NOT (design 13.2): it is resolved server-side.
        var claims = new Dictionary<string, object>
        {
            ["sub"] = user.Id.ToString(),
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["email"] = user.Email,
            ["name"] = user.FullName,
            ["role"] = user.Roles.ToArray()
        };
        if (user.Scopes.Count > 0) claims["dept_scope"] = user.Scopes.ToArray();
        if (request.EmployeeId is { } employeeId) claims["employee_id"] = employeeId.ToString();

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = jwt.Issuer,
            Audience = jwt.Audience,
            Claims = claims,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = _credentials
        });

        return new AccessTokenResult(token, expires);
    }

    public RefreshSecret NewRefreshSecret()
    {
        var raw = RefreshSecrets.NewRaw();
        return new RefreshSecret(raw, RefreshSecrets.Hash(raw));
    }

    public string HashRefreshSecret(string raw) => RefreshSecrets.Hash(raw);
}