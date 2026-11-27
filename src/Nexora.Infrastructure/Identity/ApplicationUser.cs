using Microsoft.AspNetCore.Identity;
using Nexora.Domain.Common;
using Nexora.Domain.Identity;
using Nexora.Domain.Identity.Events;

namespace Nexora.Infrastructure.Identity;

public sealed class UserRole : IAuditedEntity
{
    public Guid UserId { get; set; }
    public int RoleId { get; set; }
}

public sealed class UserScope : IAuditedEntity
{
    public Guid UserId { get; set; }
    public string ScopeCode { get; set; } = null!;
}

/// <summary>
/// ASP.NET Core Identity user (credentials, lockout, security stamp come from IdentityUser) plus Nexora's
/// access model. Lives in Infrastructure because it inherits a framework type; Domain stays dependency-free.
/// </summary>
public sealed class ApplicationUser : IdentityUser<Guid>, IHasDomainEvents, IAuditedEntity
{
    private readonly List<IDomainEvent> _domainEvents = [];

    public string FullName { get; private set; } = "";
    public Guid? CompanyId { get; private set; }                 // reserved for multi-tenancy (A-1)
    public bool IsActive { get; private set; } = true;
    public bool IsDeleted { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ModifiedAtUtc { get; private set; }

    public ICollection<UserRole> UserRoles { get; } = [];
    public ICollection<UserScope> UserScopes { get; } = [];

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();
    public void ClearDomainEvents() => _domainEvents.Clear();

    public static ApplicationUser Create(string email, string fullName, IReadOnlyCollection<int> roleIds,
        IReadOnlyCollection<string> scopes, DateTime nowUtc)
    {
        UserAccessRules.EnsureHasRole(roleIds);
        var normalizedScopes = UserAccessRules.NormalizeScopes(scopes);

        var user = new ApplicationUser
        {
            Id = SequentialGuid.New(),
            UserName = email,                                    // login name = e-mail
            Email = email,
            EmailConfirmed = true,                               // accounts are created by an admin, not self-registered
            FullName = fullName.Trim(),
            IsActive = true,
            CreatedAtUtc = nowUtc,
            LockoutEnabled = true                                // lockout applies to every user (design 31.1)
        };

        foreach (var roleId in roleIds.Distinct())
            user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = roleId });
        foreach (var scope in normalizedScopes)
            user.UserScopes.Add(new UserScope { UserId = user.Id, ScopeCode = scope });

        user._domainEvents.Add(new UserCreated(user.Id, email));
        return user;
    }

    /// <summary>Call on a user loaded with its UserRoles.</summary>
    public bool SetRoles(IReadOnlyCollection<int> roleIds, DateTime nowUtc)
    {
        UserAccessRules.EnsureHasRole(roleIds);
        var wanted = roleIds.ToHashSet();

        var toRemove = UserRoles.Where(r => !wanted.Contains(r.RoleId)).ToList();
        var toAdd = wanted.Except(UserRoles.Select(r => r.RoleId)).ToList();
        if (toRemove.Count == 0 && toAdd.Count == 0) return false;

        foreach (var r in toRemove) UserRoles.Remove(r);
        foreach (var id in toAdd) UserRoles.Add(new UserRole { UserId = Id, RoleId = id });

        ModifiedAtUtc = nowUtc;
        _domainEvents.Add(new UserRoleChanged(Id, wanted));
        return true;
    }

    /// <summary>Call on a user loaded with its UserScopes.</summary>
    public bool SetScopes(IEnumerable<string> scopes, DateTime nowUtc)
    {
        var wanted = UserAccessRules.NormalizeScopes(scopes).ToHashSet();

        var toRemove = UserScopes.Where(s => !wanted.Contains(s.ScopeCode)).ToList();
        var toAdd = wanted.Except(UserScopes.Select(s => s.ScopeCode)).ToList();
        if (toRemove.Count == 0 && toAdd.Count == 0) return false;

        foreach (var s in toRemove) UserScopes.Remove(s);
        foreach (var code in toAdd) UserScopes.Add(new UserScope { UserId = Id, ScopeCode = code });

        ModifiedAtUtc = nowUtc;
        return true;
    }

    public bool SetActive(bool isActive, DateTime nowUtc)
    {
        if (IsActive == isActive) return false;
        IsActive = isActive;
        ModifiedAtUtc = nowUtc;
        return true;
    }

    public void Rename(string fullName, DateTime nowUtc)
    {
        FullName = fullName.Trim();
        ModifiedAtUtc = nowUtc;
    }
}

