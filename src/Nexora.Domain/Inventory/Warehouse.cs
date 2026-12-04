using Nexora.Domain.Common;
using Nexora.Domain.Inventory.Events;

namespace Nexora.Domain.Inventory;

public sealed class Warehouse : AggregateRoot<Guid>, IAuditedEntity
{
    public const int NameMaxLength = 200;
    public const int AddressMaxLength = 300;

    private Warehouse() { Code = null!; Name = null!; }   // EF Core only

    private Warehouse(Guid id, WarehouseCode code, string name, string? address) : base(id)
    {
        Code = code;
        Name = name;
        Address = address;
        IsActive = true;
    }

    public Guid? CompanyId { get; private set; }          // reserved for future multi-tenancy (A-1); never filtered
    public WarehouseCode Code { get; private set; }
    public string Name { get; private set; }
    public string? Address { get; private set; }
    public bool IsActive { get; private set; }

    public static Warehouse Create(WarehouseCode code, string name, string? address)
    {
        var warehouse = new Warehouse(
            SequentialGuid.New(),
            code,
            RequireText(name, NameMaxLength, "WAREHOUSE_NAME_INVALID", "Warehouse name"),
            OptionalText(address, AddressMaxLength, "WAREHOUSE_ADDRESS_INVALID", "Warehouse address"));

        warehouse.Raise(new WarehouseCreated(warehouse.Id, code.Value, warehouse.Name));
        return warehouse;
    }

    public void Deactivate()
    {
        if (!IsActive)
            throw new DomainException("WAREHOUSE_ALREADY_INACTIVE", "Warehouse is already inactive.");

        // NOTE (Week 3): "cannot deactivate while stock remains" is NOT checked here.
        // Warehouse cannot see StockItem aggregates, so the handler enforces it.
        IsActive = false;
    }

    private static string RequireText(string? value, int max, string code, string field)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) throw new DomainException(code, $"{field} is required.");
        if (v.Length > max) throw new DomainException(code, $"{field} must be at most {max} characters.");
        return v;
    }

    private static string? OptionalText(string? value, int max, string code, string field)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        if (v.Length > max) throw new DomainException(code, $"{field} must be at most {max} characters.");
        return v;
    }
}