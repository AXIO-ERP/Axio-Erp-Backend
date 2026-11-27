using System.Globalization;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Nexora.Infrastructure.Persistence.Common;

internal sealed record AuditEntryData(
    string EntityType, string EntityId, bool KeyIsTemporary,
    IReadOnlyDictionary<string, object?>? OldValues, IReadOnlyDictionary<string, object?>? NewValues);

/// <summary>Turns one tracked entity into "what it was" and "what it is now".</summary>
internal static class AuditDiff
{
    // Never audit secrets, and skip columns that change on every login (the audit row carries its own timestamp).
    private static readonly HashSet<string> Ignored = new(StringComparer.Ordinal)
    {
        "PasswordHash", "SecurityStamp", "ConcurrencyStamp", "NormalizedEmail", "NormalizedUserName",
        "AccessFailedCount", "LockoutEnd", "ModifiedAtUtc"
    };

    public static AuditEntryData? Build(EntityEntry entry)
    {
        var state = entry.State;
        var oldValues = state is EntityState.Modified or EntityState.Deleted ? new SortedDictionary<string, object?>(StringComparer.Ordinal) : null;
        var newValues = state is EntityState.Modified or EntityState.Added ? new SortedDictionary<string, object?>(StringComparer.Ordinal) : null;

        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;
            if (Ignored.Contains(name)) continue;

            switch (state)
            {
                case EntityState.Added:
                    newValues![name] = property.CurrentValue;
                    break;
                case EntityState.Deleted:
                    oldValues![name] = property.OriginalValue;
                    break;
                case EntityState.Modified when property.IsModified && !Equals(property.OriginalValue, property.CurrentValue):
                    oldValues![name] = property.OriginalValue;
                    newValues![name] = property.CurrentValue;
                    break;
            }
        }

        // Only technical columns changed (e.g. a failed-login counter): nothing worth an audit row.
        if (state == EntityState.Modified && newValues!.Count == 0) return null;

        var temporary = entry.Properties.Any(p => p.Metadata.IsPrimaryKey() && p.IsTemporary);
        return new AuditEntryData(TypeName(entry), temporary ? "" : KeyOf(entry), temporary, oldValues, newValues);
    }

    /// <summary>"3:12" for the composite key (RoleId, PermissionId). Call again after save for database-generated keys.</summary>
    public static string KeyOf(EntityEntry entry) =>
        string.Join(':', entry.Properties.Where(p => p.Metadata.IsPrimaryKey())
            .Select(p => Convert.ToString(p.CurrentValue, CultureInfo.InvariantCulture)));

    private static string TypeName(EntityEntry entry)
    {
        var name = entry.Metadata.ClrType.Name;
        return name == "ApplicationUser" ? "User" : name;        // the API speaks of "User", not of the Identity class
    }

    public static IReadOnlyDictionary<string, object?> CurrentValues(
    EntityEntry entry)
    {
        var values = new SortedDictionary<string, object?>(
            StringComparer.Ordinal);

        foreach (var property in entry.Properties)
        {
            var name = property.Metadata.Name;

            if (Ignored.Contains(name))
                continue;

            values[name] = property.CurrentValue;
        }

        return values;
    }
}