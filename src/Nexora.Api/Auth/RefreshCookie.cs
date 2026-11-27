namespace Nexora.Api.Auth;

/// <summary>Bound from the "RefreshCookie" section. Secure is true by default; only appsettings.Development.json turns it off (plain http on localhost).</summary>
public sealed class RefreshCookieSettings
{
    public string Name { get; set; } = "nexora_rt";
    public bool Secure { get; set; } = true;
    public string Path { get; set; } = "/api/v1/auth";      // the browser sends the cookie ONLY to the auth endpoints
}

public sealed class RefreshCookie(Microsoft.Extensions.Options.IOptions<RefreshCookieSettings> options)
{
    private readonly RefreshCookieSettings _settings = options.Value;

    public string? Read(HttpRequest request) => request.Cookies.TryGetValue(_settings.Name, out var value) ? value : null;

    /// <summary>Design 13.2: httpOnly (JavaScript cannot read it), Secure, SameSite=Strict (never sent on cross-site requests).</summary>
    public void Write(HttpResponse response, string rawToken, DateTime expiresAtUtc) =>
        response.Cookies.Append(_settings.Name, rawToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = _settings.Secure,
            SameSite = SameSiteMode.Strict,
            Path = _settings.Path,
            Expires = new DateTimeOffset(DateTime.SpecifyKind(expiresAtUtc, DateTimeKind.Utc))
        });

    public void Clear(HttpResponse response) =>
        response.Cookies.Delete(_settings.Name, new CookieOptions
        {
            HttpOnly = true,
            Secure = _settings.Secure,
            SameSite = SameSiteMode.Strict,
            Path = _settings.Path
        });
}