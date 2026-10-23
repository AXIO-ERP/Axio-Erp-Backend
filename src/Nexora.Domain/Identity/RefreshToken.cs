using Nexora.Domain.Common;

namespace Nexora.Domain.Identity;

public enum RefreshTokenState
{
    Active,
    Expired,
    /// <summary>Explicitly revoked (logout / admin) and never rotated: nothing to cascade.</summary>
    Revoked,
    /// <summary>Rotated a moment ago: almost certainly a second browser tab racing the first. Reject, don't punish.</summary>
    RotatedWithinGrace,
    /// <summary>A token that was already rotated is being replayed: assume theft and revoke the chain.</summary>
    ReuseDetected
}

/// <summary>
/// One opaque refresh token. Only its SHA-256 hash is stored (never the raw value).
/// Invariant (design 5.1): a refresh token can only be redeemed once.
/// </summary>
public sealed class RefreshToken : Entity<Guid>
{
    private RefreshToken() { TokenHash = null!; }   // EF Core only

    private RefreshToken(Guid id, Guid userId, string tokenHash, DateTime nowUtc, DateTime expiresAtUtc, string? ip) : base(id)
    {
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAtUtc = nowUtc;
        ExpiresAtUtc = expiresAtUtc;
        CreatedByIp = ip;
    }

    public Guid UserId { get; private set; }
    public string TokenHash { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public string? CreatedByIp { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public Guid? ReplacedByTokenId { get; private set; }

    public static RefreshToken Issue(Guid userId, string tokenHash, DateTime nowUtc, TimeSpan lifetime, string? ip)
    {
        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new DomainException("REFRESH_TOKEN_HASH_REQUIRED", "Refresh token hash is required.");
        if (lifetime <= TimeSpan.Zero)
            throw new DomainException("REFRESH_TOKEN_LIFETIME_INVALID", "Refresh token lifetime must be positive.");

        return new RefreshToken(SequentialGuid.New(), userId, tokenHash, nowUtc, nowUtc.Add(lifetime), ip);
    }

    public RefreshTokenState Evaluate(DateTime nowUtc, TimeSpan reuseGrace)
    {
        // Check if expired first
        if (nowUtc >= ExpiresAtUtc)
            return RefreshTokenState.Expired;

        // Then check revocation status
        if (RevokedAtUtc is { } revokedAt)
        {
            if (ReplacedByTokenId is null)
                return RefreshTokenState.Revoked;

            // Special case: if grace period is zero, treat any rotation as immediate revocation
            if (reuseGrace == TimeSpan.Zero)
                return RefreshTokenState.Revoked;

            return nowUtc - revokedAt <= reuseGrace ? RefreshTokenState.RotatedWithinGrace : RefreshTokenState.ReuseDetected;
        }

        return RefreshTokenState.Active;
    }

    /// <summary>Redeems this token: revokes it and returns its single successor.</summary>
    public RefreshToken RotateTo(string newTokenHash, DateTime nowUtc, TimeSpan lifetime, string? ip)
    {
        if (RevokedAtUtc is not null || nowUtc >= ExpiresAtUtc)
            throw new DomainException("REFRESH_TOKEN_NOT_ACTIVE", "Only an active refresh token can be rotated.");

        var next = Issue(UserId, newTokenHash, nowUtc, lifetime, ip);
        RevokedAtUtc = nowUtc;
        ReplacedByTokenId = next.Id;
        return next;
    }

    /// <summary>Idempotent: revoking twice keeps the first timestamp.</summary>
    public void Revoke(DateTime nowUtc) => RevokedAtUtc ??= nowUtc;
}

public static class RefreshTokenChain
{
    /// <summary>
    /// Follows ReplacedByTokenId from <paramref name="start"/> and revokes every token still active.
    /// A stolen-then-replayed token therefore also kills the token the real user (or the thief) holds now.
    /// </summary>
    public static int RevokeDescendants(RefreshToken start, Func<Guid, RefreshToken?> find, DateTime nowUtc)
    {
        var revoked = 0;
        var seen = new HashSet<Guid> { start.Id };
        var current = start;

        while (current.ReplacedByTokenId is { } nextId && seen.Add(nextId))
        {
            var next = find(nextId);
            if (next is null) break;

            if (next.RevokedAtUtc is null)
            {
                next.Revoke(nowUtc);
                revoked++;
            }

            current = next;
        }

        return revoked;
    }
}