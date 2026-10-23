using Nexora.Domain.Common;

namespace Nexora.Domain.Identity;

public sealed class RolePermission : IAuditedEntity
{
    private RolePermission() { }
    public RolePermission(int permissionId) => PermissionId = permissionId;

    public int RoleId { get; private set; }
    public int PermissionId { get; private set; }
}

public sealed class Role : AggregateRoot<int>, IAuditedEntity
{
    public const int NameMaxLength = 100;

    private readonly List<RolePermission> _permissions = [];

    private Role() { Name = null!; }   // EF Core only

    private Role(string name) => Name = name;

    public Guid? CompanyId { get; private set; }          // reserved for multi-tenancy (A-1); never filtered
    public string Name { get; private set; }
    public IReadOnlyCollection<RolePermission> Permissions => _permissions;

    public bool IsBuiltIn => Nexora.Domain.Identity.Permissions.RoleNames.BuiltIn.Contains(Name, StringComparer.OrdinalIgnoreCase);

    public static Role Create(string? name)
    {
        var value = name?.Trim();

        if (string.IsNullOrEmpty(value))
            throw new DomainException("ROLE_NAME_REQUIRED", "Role name is required.");
        if (value.Length > NameMaxLength)
            throw new DomainException("ROLE_NAME_TOO_LONG", $"Role name must be at most {NameMaxLength} characters.");

        return new Role(value);
    }

    /// <summary>Replaces the permission set, touching only the rows that really changed (clean audit trail).</summary>
    public void SetPermissions(IReadOnlyCollection<int> permissionIds)
    {
        var wanted = permissionIds.ToHashSet();

        _permissions.RemoveAll(p => !wanted.Contains(p.PermissionId));

        var existing = _permissions.Select(p => p.PermissionId).ToHashSet();
        foreach (var id in wanted.Where(id => !existing.Contains(id)))
            _permissions.Add(new RolePermission(id));
    }

    /// <summary>
    /// The nine built-in roles ARE the RBAC matrix of the PRD (design 1.3). Their permission sets are owned by code
    /// (RoleCatalog, re-applied by the seeder), so the admin API may neither change nor delete them. Custom roles are free.
    /// </summary>
    public void EnsureCanBeModified()
    {
        if (IsBuiltIn)
            throw new DomainException("ROLE_BUILT_IN", "Built-in roles cannot be changed or deleted. Create a custom role instead.");
    }

    public void EnsureCanBeDeleted() => EnsureCanBeModified();
}