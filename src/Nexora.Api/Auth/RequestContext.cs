using Nexora.Api.Middleware;
using Nexora.Application.Common.Interfaces;

namespace Nexora.Api.Auth;

/// <summary>Where the request came from: stamped on refresh tokens and audit rows (design 24.1).</summary>
public sealed class RequestContext(IHttpContextAccessor accessor) : IRequestContext
{
    private HttpContext? Http => accessor.HttpContext;

    // Behind nginx this is the proxy's address unless UseForwardedHeaders is configured (Program.cs, Week 12 hardens it).
    // MapToIPv4() is only safe for IPv4-mapped addresses ("::ffff:1.2.3.4"): on a real IPv6 address such as ::1 it keeps just
    // the last 32 bits and would store "0.0.0.1". So map only when the address really is IPv4-mapped.
    public string? IpAddress => Http?.Connection.RemoteIpAddress is { } ip
        ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString()
        : null;

    public string? UserAgent => Http?.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null;

    /// <summary>The audit column is a GUID; the correlation middleware accepts any short safe id, so non-GUID ids simply yield null.</summary>
    public Guid? CorrelationId =>
        Http?.Items[CorrelationIdMiddleware.HeaderName] is string id && Guid.TryParse(id, out var guid) ? guid : null;
}
