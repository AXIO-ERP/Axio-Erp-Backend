using System.Globalization;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

using Nexora.Domain.Common;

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
        "AccessFailedCount", "LockoutEnd", "ModifiedAtUtc",
        "ModifiedByUserId"                                       // Week 3: the audit row names the actor, so the column adds only noise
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
                    newValues![name] = Plain(property.CurrentValue);
                    break;
                case EntityState.Deleted:
                    oldValues![name] = Plain(property.OriginalValue);
                    break;
                case EntityState.Modified when property.IsModified && !Equals(property.OriginalValue, property.CurrentValue):
                    oldValues![name] = Plain(property.OriginalValue);
                    newValues![name] = Plain(property.CurrentValue);
                    break;
            }
        }

        // Only technical columns changed (e.g. a failed-login counter): nothing worth an audit row.
        if (state == EntityState.Modified && newValues!.Count == 0) return null;

        var temporary = entry.Properties.Any(p => p.Metadata.IsPrimaryKey() && p.IsTemporary);
        return new AuditEntryData(TypeName(entry), temporary ? "" : KeyOf(entry), temporary, oldValues, newValues);
    }

    /// <summary>
    /// Week 3: a value object must not reach the JSON serializer as an object graph ({"Amount":12.5}, {"Value":"LAP-001"}).
    /// Money becomes its number, every other value object its text, so the audit log reads "UnitPrice": 12.5.
    /// </summary>
    internal static object? Plain(object? value) => value switch
    {
        null => null,
        Money money => money.Amount,
        ValueObject other => other.ToString(),
        _ => value
    };

    /// <summary>"3:12" for the composite key (RoleId, PermissionId). Call again after save for database-generated keys.</summary>
    public static string KeyOf(EntityEntry entry) =>
        string.Join(':', entry.Properties.Where(p => p.Metadata.IsPrimaryKey())
            .Select(p => Convert.ToString(p.CurrentValue, CultureInfo.InvariantCulture)));

    private static string TypeName(EntityEntry entry)
    {
        var name = entry.Metadata.ClrType.Name;
        return name == "ApplicationUser" ? "User" : name;        // the API speaks of "User", not of the Identity class
    }

    public static IReadOnlyDictionary<string, object?> CurrentValues(EntityEntry entry)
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