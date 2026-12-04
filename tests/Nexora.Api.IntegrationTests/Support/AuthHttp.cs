using System.Net.Http.Json;
using System.Text.Json;

namespace Nexora.Api.IntegrationTests;

public sealed record TestUser(Guid Id, string Email, string Password);

/// <summary>A signed-in user: an HttpClient with the bearer token attached, plus the refresh token a browser would hold in its cookie jar.</summary>
public sealed class Session(HttpClient client, string accessToken, string refreshToken, JsonElement profile) : IDisposable
{
    public HttpClient Client { get; } = client;
    public string AccessToken { get; } = accessToken;
    public string RefreshToken { get; } = refreshToken;
    public JsonElement Profile { get; } = profile;
    public Guid UserId => Profile.GetProperty("id").GetGuid();

    public void Dispose() => Client.Dispose();
}

public static class AuthHttp
{
    public const string CookieName = "nexora_rt";

    /// <summary>The raw Set-Cookie header for the refresh cookie (flags included), or null when the response did not set it.</summary>
    public static string? RawRefreshCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith(CookieName + "=", StringComparison.Ordinal))
            : null;

    /// <summary>The cookie VALUE: null when no cookie was set, empty string when the server deleted it.</summary>
    public static string? ReadRefreshCookie(HttpResponseMessage response)
    {
        var raw = RawRefreshCookie(response);
        return raw is null ? null : raw[(CookieName.Length + 1)..].Split(';')[0];
    }

    /// <summary>What the browser does automatically: send the cookie to /api/v1/auth/*. We do it by hand.</summary>
    public static Task<HttpResponseMessage> PostWithCookieAsync(this HttpClient client, string url, string refreshToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Cookie", $"{CookieName}={refreshToken}");
        return client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> RefreshAsync(this HttpClient client, string refreshToken) =>
        client.PostWithCookieAsync("/api/v1/auth/refresh", refreshToken);

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(json);

        return document.RootElement.Clone();
    }

    public static async Task<string?> ErrorCodeAsync(this HttpResponseMessage response)
    {
        var body = await response.ReadJsonAsync();
        return body.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e.GetProperty("code").GetString() : null;
    }
}