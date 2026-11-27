namespace Nexora.Application.Identity;

/// <summary>Token and cache lifetimes. Defaults are the values fixed by design 13.2 and 16.1.</summary>
public sealed record AuthSettings
{
    public int AccessTokenMinutes { get; init; } = 15;           // design 13.2
    public int RefreshTokenDays { get; init; } = 7;              // design 13.2
    public int RefreshReuseGraceSeconds { get; init; } = 10;     // recommended: tolerates two browser tabs refreshing together
    public int PermissionCacheMinutes { get; init; } = 15;       // design 16.1

    public TimeSpan AccessTokenLifetime => TimeSpan.FromMinutes(AccessTokenMinutes);
    public TimeSpan RefreshTokenLifetime => TimeSpan.FromDays(RefreshTokenDays);
    public TimeSpan RefreshReuseGrace => TimeSpan.FromSeconds(RefreshReuseGraceSeconds);
    public TimeSpan PermissionCacheTtl => TimeSpan.FromMinutes(PermissionCacheMinutes);
}