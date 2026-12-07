using Nexora.Domain.Common;

namespace Nexora.Domain.Identity;

/// <summary>0 = Deny, 1 = Grant. The numbers match the tinyint column and its check constraint.</summary>
public enum PermissionEffect : byte
{
    Deny = 0,
    Grant = 1
}

public static class PermissionEffects
{
    /// <summary>Only the names "Grant" and "Deny" are accepted (case-insensitive, trimmed); numbers are not.</summary>
    public static bool TryParse(string? value, out PermissionEffect effect)
    {
        var text = value?.Trim();

        if (string.Equals(text, nameof(PermissionEffect.Grant), StringComparison.OrdinalIgnoreCase))
        {
            effect = PermissionEffect.Grant;
            return true;
        }

        if (string.Equals(text, nameof(PermissionEffect.Deny), StringComparison.OrdinalIgnoreCase))
        {
            effect = PermissionEffect.Deny;
            return true;
        }

        effect = default;
        return false;
    }

    public static PermissionEffect Parse(string? value) =>
        TryParse(value, out var effect)
            ? effect
            : throw new DomainException("PERMISSION_EXCEPTION_EFFECT_INVALID", "Effect must be 'Grant' or 'Deny'.");

    public static string Name(PermissionEffect effect) =>
        effect == PermissionEffect.Grant ? nameof(PermissionEffect.Grant) : nameof(PermissionEffect.Deny);
}

/// <summary>
/// One user-specific override for one permission: a Grant adds a permission the roles do not give,
/// a Deny removes one the roles do give. Deny always wins. One row per (UserId, PermissionId).
/// </summary>
public sealed class UserPermissionException : Entity<Guid>, IAuditedEntity
{
    public const int ReasonMaxLength = 500;

    private UserPermissionException() { Reason = null!; }   // EF Core only

    private UserPermissionException(Guid id, Guid userId, int permissionId, PermissionEffect effect, string reason,
        DateTime? expiresAtUtc, Guid actorUserId, DateTime nowUtc) : base(id)
    {
        UserId = userId;
        PermissionId = permissionId;
        Effect = effect;
        Reason = reason;
        ExpiresAtUtc = expiresAtUtc;
        CreatedAtUtc = nowUtc;
        CreatedByUserId = actorUserId;
    }

    public Guid UserId { get; private set; }
    public int PermissionId { get; private set; }
    public PermissionEffect Effect { get; private set; }
    public string Reason { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTime? ModifiedAtUtc { get; private set; }
    public Guid? ModifiedByUserId { get; private set; }

    public static UserPermissionException Create(Guid userId, int permissionId, PermissionEffect effect, string? reason,
        DateTime? expiresAtUtc, Guid actorUserId, DateTime nowUtc)
    {
        if (userId == Guid.Empty)
            throw new DomainException("PERMISSION_EXCEPTION_USER_REQUIRED", "The target user is required.");
        if (permissionId <= 0)
            throw new DomainException("PERMISSION_EXCEPTION_PERMISSION_REQUIRED", "The permission is required.");
        if (actorUserId == Guid.Empty)
            throw new DomainException("PERMISSION_EXCEPTION_ACTOR_REQUIRED", "The acting user is required.");
        if (!Enum.IsDefined(effect))
            throw new DomainException("PERMISSION_EXCEPTION_EFFECT_INVALID", "Effect must be 'Grant' or 'Deny'.");

        var trimmed = ValidateReason(reason);
        ValidateExpiry(expiresAtUtc, nowUtc);

        return new UserPermissionException(SequentialGuid.New(), userId, permissionId, effect, trimmed, expiresAtUtc, actorUserId, nowUtc);
    }

    public void Update(PermissionEffect effect, string? reason, DateTime? expiresAtUtc, Guid actorUserId, DateTime nowUtc)
    {
        if (actorUserId == Guid.Empty)
            throw new DomainException("PERMISSION_EXCEPTION_ACTOR_REQUIRED", "The acting user is required.");
        if (!Enum.IsDefined(effect))
            throw new DomainException("PERMISSION_EXCEPTION_EFFECT_INVALID", "Effect must be 'Grant' or 'Deny'.");

        var trimmed = ValidateReason(reason);
        ValidateExpiry(expiresAtUtc, nowUtc);

        Effect = effect;
        Reason = trimmed;
        ExpiresAtUtc = expiresAtUtc;
        ModifiedAtUtc = nowUtc;
        ModifiedByUserId = actorUserId;
    }

    /// <summary>An expired row stays in the database for history but no longer changes the effective set.</summary>
    public bool IsActive(DateTime nowUtc) => ExpiresAtUtc is null || ExpiresAtUtc > nowUtc;

    private static string ValidateReason(string? reason)
    {
        var value = reason?.Trim();

        if (string.IsNullOrEmpty(value))
            throw new DomainException("PERMISSION_EXCEPTION_REASON_REQUIRED", "A reason is required.");
        if (value.Length > ReasonMaxLength)
            throw new DomainException("PERMISSION_EXCEPTION_REASON_TOO_LONG", $"The reason must be at most {ReasonMaxLength} characters.");

        return value;
    }

    private static void ValidateExpiry(DateTime? expiresAtUtc, DateTime nowUtc)
    {
        if (expiresAtUtc is { } expiry && expiry <= nowUtc)
            throw new DomainException("PERMISSION_EXCEPTION_EXPIRY_INVALID", "ExpiresAtUtc must be later than the current UTC time.");
    }
}