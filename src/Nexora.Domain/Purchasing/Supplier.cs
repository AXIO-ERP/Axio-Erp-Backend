using Nexora.Domain.Common;

namespace Nexora.Domain.Purchasing;

/// <summary>
/// Someone we buy from (design 5.2 Purchasing). Schema v2 gives it a name, a contact e-mail and phone, and a cached AI score.
/// Deactivating keeps history; a soft delete (IsDeleted) removes it from every list. Week 5 adds the guard "no open purchase order".
/// </summary>
public sealed class Supplier : AggregateRoot<Guid>, IAuditedEntity
{
    public const int NameMaxLength = 200;
    public const int EmailMaxLength = 256;
    public const int PhoneMaxLength = 50;

    private Supplier() { Name = null!; }                                   // EF Core only

    private Supplier(Guid id) : base(id) { Name = null!; }

    public Guid? CompanyId { get; private set; }                            // reserved (A-1); never filtered
    public string Name { get; private set; }
    public string? Email { get; private set; }
    public string? Phone { get; private set; }

    /// <summary>AI-computed and cached (Schema v2). Nothing in Week 4 writes it: Week 10's job will, through its own method.</summary>
    public decimal? PerformanceScore { get; private set; }

    public bool IsActive { get; private set; }
    public bool IsDeleted { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public Guid? CreatedByUserId { get; private set; }

    public static Supplier Create(string name, string? email, string? phone, DateTime nowUtc, Guid? userId) =>
        new(SequentialGuid.New())
        {
            Name = RequireName(name),
            Email = NormalizeEmail(email),
            Phone = NormalizePhone(phone),
            IsActive = true,
            CreatedAtUtc = nowUtc,
            CreatedByUserId = userId
        };

    public void Update(string name, string? email, string? phone)
    {
        EnsureNotDeleted();
        Name = RequireName(name);
        Email = NormalizeEmail(email);
        Phone = NormalizePhone(phone);
    }

    /// <summary>Deactivated suppliers cannot receive new purchase orders (Week 5) but stay in the history.</summary>
    public void Deactivate() { EnsureNotDeleted(); IsActive = false; }

    public void Activate() { EnsureNotDeleted(); IsActive = true; }

    public void Delete()
    {
        if (IsDeleted) return;                                              // deleting twice is not an error: the end state is the same
        IsDeleted = true;
        IsActive = false;
    }

    private void EnsureNotDeleted()
    {
        if (IsDeleted) throw new DomainException("SUPPLIER_DELETED", "This supplier was deleted.");
    }

    private static string RequireName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed)) throw new DomainException("SUPPLIER_NAME_REQUIRED", "A supplier needs a name.");
        if (trimmed.Length > NameMaxLength) throw new DomainException("SUPPLIER_NAME_TOO_LONG", $"A supplier name has at most {NameMaxLength} characters.");
        return trimmed;
    }

    private static string? NormalizeEmail(string? email)
    {
        var trimmed = email?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        // Deliberately loose: one '@', something on both sides. Real verification is "send a mail and see" (Week 8), not a regex.
        var at = trimmed.IndexOf('@');
        if (trimmed.Length > EmailMaxLength || at <= 0 || at != trimmed.LastIndexOf('@') || at == trimmed.Length - 1 || trimmed.Contains(' '))
            throw new DomainException("SUPPLIER_EMAIL_INVALID", "The supplier e-mail address is not valid.");
        return trimmed.ToLowerInvariant();
    }

    private static string? NormalizePhone(string? phone)
    {
        var trimmed = phone?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > PhoneMaxLength) throw new DomainException("SUPPLIER_PHONE_TOO_LONG", $"A phone number has at most {PhoneMaxLength} characters.");
        return trimmed;
    }
}
