using Nexora.Domain.Common;

namespace Nexora.Domain.Identity;

/// <summary>Invariants of a user's access (design 5.1: "a user must have at least one role").</summary>
public static class UserAccessRules
{
    public static void EnsureHasRole(IReadOnlyCollection<int> roleIds)
    {
        if (roleIds.Count == 0)
            throw new DomainException("USER_REQUIRES_ROLE", "A user must have at least one role.");
    }

    public static IReadOnlyList<string> NormalizeScopes(IEnumerable<string> scopes)
    {
        var result = new List<string>();
        foreach (var raw in scopes)
        {
            var match = Nexora.Domain.Identity.Permissions.ScopeCodes.Valid.FirstOrDefault(s => s.Equals(raw?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainException("SCOPE_INVALID", $"Unknown department scope '{raw}'. Valid: {string.Join(", ", Nexora.Domain.Identity.Permissions.ScopeCodes.Valid)}.");
            if (!result.Contains(match)) result.Add(match);
        }
        return result;
    }
}