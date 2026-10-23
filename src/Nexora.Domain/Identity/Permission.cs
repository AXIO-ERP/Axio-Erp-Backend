using Nexora.Domain.Common;

namespace Nexora.Domain.Identity;

public sealed class Permission : Entity<int>, IAuditedEntity
{
    public const int CodeMaxLength = 100;

    private Permission() { Code = null!; }   // EF Core only

    private Permission(int id, string code) : base(id)
    {
        Code = code;
    }

    private Permission(string code) => Code = code;

    public string Code { get; private set; }

    public static Permission Create(string? code)
    {
        var value = code?.Trim();

        if (string.IsNullOrEmpty(value))
            throw new DomainException("PERMISSION_CODE_REQUIRED", "Permission code is required.");
        if (value.Length > CodeMaxLength)
            throw new DomainException("PERMISSION_CODE_TOO_LONG", $"Permission code must be at most {CodeMaxLength} characters.");
        if (!IsWellFormed(value))
            throw new DomainException("PERMISSION_CODE_INVALID", "Permission code must look like 'module.resource.action' (letters and dots only).");

        // Generate a deterministic ID based on the permission code
        int id = value.GetHashCode();
        // Ensure it's positive (Entity Ids are typically positive)
        if (id < 0)
            id = -id;

        return new Permission(id, value);
    }

    /// <summary>3 or 4 dot-separated segments, each starting with a lower-case letter, e.g. hr.leave.approve.hr.</summary>
    public static bool IsWellFormed(string code)
    {
        var parts = code.Split('.');
        return parts.Length is >= 3 and <= 4 && parts.All(p => p.Length > 0 && char.IsAsciiLetterLower(p[0]) && p.All(char.IsAsciiLetter));
    }
}