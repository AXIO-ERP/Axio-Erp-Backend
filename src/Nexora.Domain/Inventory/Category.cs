using Nexora.Domain.Common;

namespace Nexora.Domain.Inventory;

/// <summary>A node in the product category tree. The key is an identity column (Schema v2), so it is 0 until the row is saved.</summary>
public sealed class Category : Entity<int>
{
    public const int NameMaxLength = 100;
    private const int MaxDepth = 64;                              // a loop guard for corrupted data, not a business rule

    private Category() { Name = null!; }                          // EF Core only

    private Category(string name, int? parentCategoryId)
    {
        Name = name;
        ParentCategoryId = parentCategoryId;
    }

    public Guid? CompanyId { get; private set; }                  // reserved for multi-tenancy (A-1); never filtered
    public string Name { get; private set; }
    public int? ParentCategoryId { get; private set; }

    public static Category Create(string name, int? parentCategoryId)
    {
        if (parentCategoryId is <= 0)
            throw new DomainException("CATEGORY_PARENT_INVALID", "Parent category id is invalid.");

        return new Category(RequireName(name), parentCategoryId);
    }

    public void Rename(string name) => Name = RequireName(name);

    /// <summary>
    /// Moves this category under another (or to the top when null). <paramref name="parentOf"/> answers "who is the parent of category X?"
    /// for every existing category; the domain walks up from the new parent and refuses a move that would make a category its own ancestor.
    /// </summary>
    public void MoveTo(int? newParentId, IReadOnlyDictionary<int, int?> parentOf)
    {
        if (newParentId is not null)
        {
            if (newParentId == Id)
                throw new DomainException("CATEGORY_CYCLE", "A category cannot be its own parent.");

            if (!parentOf.ContainsKey(newParentId.Value))
                throw new DomainException("CATEGORY_PARENT_INVALID", "Parent category does not exist.");

            var cursor = newParentId;
            for (var depth = 0; cursor is not null; depth++)
            {
                if (cursor == Id)
                    throw new DomainException("CATEGORY_CYCLE", "A category cannot be moved under one of its own descendants.");

                if (depth > MaxDepth)
                    throw new DomainException("CATEGORY_CYCLE", "The category tree is too deep or contains a loop.");

                cursor = parentOf.TryGetValue(cursor.Value, out var next) ? next : null;
            }
        }

        ParentCategoryId = newParentId;
    }

    private static string RequireName(string? name)
    {
        var value = name?.Trim();
        if (string.IsNullOrEmpty(value))
            throw new DomainException("CATEGORY_NAME_INVALID", "Category name is required.");
        if (value.Length > NameMaxLength)
            throw new DomainException("CATEGORY_NAME_INVALID", $"Category name must be at most {NameMaxLength} characters.");
        return value;
    }
}
