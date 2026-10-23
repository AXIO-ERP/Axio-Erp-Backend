using P = Nexora.Domain.Identity.Permissions;

namespace Nexora.Domain.Identity;

/// <summary>
/// The RBAC matrix of the PRD, written as code. The seeder re-applies it to the nine built-in roles at every start
/// (the code is the source of truth for built-ins); custom roles created through the API are never touched.
/// </summary>
public static class RoleCatalog
{
    private static readonly string[] SalesScope =
    [
        P.Crm.CustomerRead, P.Crm.CustomerManage, P.Crm.LeadRead, P.Crm.LeadManage, P.Crm.OpportunityRead, P.Crm.OpportunityManage,
        P.Sales.OrderCreate, P.Sales.OrderRead, P.Sales.OrderConfirm, P.Sales.InvoiceCreate, P.Sales.InvoiceRead, P.Sales.PaymentRecord,
        P.Reports.SalesRead, P.Inventory.ProductRead, P.Inventory.StockRead, P.Ai.ChurnRead
    ];

    private static readonly string[] PurchasingScope =
    [
        P.Purchasing.SupplierRead, P.Purchasing.SupplierManage, P.Purchasing.PrCreate, P.Purchasing.PrRead, P.Purchasing.PrApprove,
        P.Purchasing.PoCreate, P.Purchasing.PoRead, P.Purchasing.GrRead, P.Purchasing.InvoiceCreate, P.Purchasing.InvoiceRead,
        P.Reports.PurchasingRead, P.Inventory.ProductRead, P.Inventory.StockRead, P.Ai.ForecastRead,
        P.Ai.DocumentUpload, P.Ai.DocumentConfirm
    ];

    private static readonly string[] WarehouseScope =
    [
        P.Inventory.ProductRead, P.Inventory.ProductCreate, P.Inventory.ProductUpdate, P.Inventory.CategoryRead, P.Inventory.CategoryManage,
        P.Inventory.WarehouseRead, P.Inventory.WarehouseCreate, P.Inventory.WarehouseUpdate,
        P.Inventory.StockRead, P.Inventory.StockAdjust, P.Inventory.StockTransfer, P.Inventory.MovementRead,
        P.Purchasing.GrCreate, P.Purchasing.GrRead, P.Purchasing.PrCreate, P.Purchasing.PrRead,
        P.Reports.InventoryRead, P.Ai.ForecastRead
    ];

    private static readonly string[] FinanceScope =
    [
        P.Finance.TransactionRead, P.Finance.ExpenseCreate, P.Finance.ExpenseRead, P.Finance.ReportRead, P.Reports.FinanceRead
    ];

    /// <summary>Permissions a Manager gets only when the user also holds the matching DepartmentScope.</summary>
    public static IReadOnlyDictionary<string, string[]> ManagerScopes { get; } = new Dictionary<string, string[]>
    {
        [P.ScopeCodes.Sales] = SalesScope,
        [P.ScopeCodes.Purchasing] = PurchasingScope,
        [P.ScopeCodes.Warehouse] = WarehouseScope,
        [P.ScopeCodes.Finance] = FinanceScope
    };

    /// <summary>Manager permissions that need no scope (any line manager approves leave of direct reports).</summary>
    private static readonly string[] ManagerUnscoped = [P.Hr.LeaveApproveManager, P.Ai.CopilotAsk];

    /// <summary>permission code → scopes that unlock it for a Manager. Absent = unscoped.</summary>
    public static IReadOnlyDictionary<string, HashSet<string>> ScopeIndex { get; } = ManagerScopes
        .SelectMany(kv => kv.Value.Select(code => (code, scope: kv.Key)))
        .GroupBy(x => x.code)
        .ToDictionary(g => g.Key, g => g.Select(x => x.scope).ToHashSet());

    public static IReadOnlyDictionary<string, string[]> Roles { get; } = new Dictionary<string, string[]>
    {
        [P.RoleNames.Admin] =
        [
            P.Identity.UserRead, P.Identity.UserCreate, P.Identity.UserUpdate, P.Identity.UserAssignRole,
            P.Identity.RoleRead, P.Identity.RoleManage, P.Identity.PermissionRead, P.Identity.PermissionCreate, P.Identity.AuditRead
        ],
        [P.RoleNames.Ceo] =
        [
            P.Reports.DashboardRead, P.Reports.SalesRead, P.Reports.InventoryRead, P.Reports.PurchasingRead, P.Reports.FinanceRead, P.Reports.HrRead,
            P.Finance.ReportRead, P.Finance.TransactionRead, P.Sales.OrderRead, P.Sales.InvoiceRead, P.Inventory.ProductRead, P.Inventory.StockRead,
            P.Ai.CopilotAsk, P.Ai.ForecastRead, P.Ai.ChurnRead, P.Hr.LeaveSubmit, P.Hr.AttendanceRecord
        ],
        [P.RoleNames.Manager] = ManagerUnscoped.Concat(ManagerScopes.Values.SelectMany(v => v)).Distinct().ToArray(),
        [P.RoleNames.Hr] =
        [
            P.Hr.EmployeeViewAll, P.Hr.EmployeeManage, P.Hr.AttendanceViewAll, P.Hr.LeaveApproveHr, P.Hr.LeaveViewAll,
            P.Reports.HrRead, P.Ai.CopilotAsk, P.Hr.LeaveSubmit, P.Hr.AttendanceRecord
        ],
        [P.RoleNames.Sales] =
        [
            P.Crm.CustomerRead, P.Crm.CustomerManage, P.Crm.LeadRead, P.Crm.LeadManage, P.Crm.OpportunityRead, P.Crm.OpportunityManage,
            P.Sales.OrderCreate, P.Sales.OrderRead, P.Sales.InvoiceRead, P.Inventory.ProductRead, P.Inventory.StockRead,
            P.Ai.CopilotAsk, P.Ai.ChurnRead, P.Hr.LeaveSubmit, P.Hr.AttendanceRecord
        ],
        [P.RoleNames.Warehouse] =
        [
            P.Inventory.ProductRead, P.Inventory.CategoryRead, P.Inventory.WarehouseRead, P.Inventory.StockRead, P.Inventory.MovementRead,
            P.Purchasing.PrCreate, P.Purchasing.PrRead, P.Purchasing.GrRead, P.Ai.CopilotAsk, P.Hr.LeaveSubmit, P.Hr.AttendanceRecord
        ],
        [P.RoleNames.Purchasing] =
        [
            P.Purchasing.SupplierRead, P.Purchasing.SupplierManage, P.Purchasing.PrCreate, P.Purchasing.PrRead, P.Purchasing.PoCreate, P.Purchasing.PoRead,
            P.Purchasing.GrRead, P.Purchasing.InvoiceCreate, P.Purchasing.InvoiceRead, P.Inventory.ProductRead, P.Inventory.StockRead,
            P.Ai.CopilotAsk, P.Ai.ForecastRead, P.Ai.DocumentUpload, P.Hr.LeaveSubmit, P.Hr.AttendanceRecord
        ],
        [P.RoleNames.Finance] =
        [
            P.Finance.TransactionRead, P.Finance.ExpenseCreate, P.Finance.ExpenseRead, P.Finance.ReportRead, P.Reports.FinanceRead,
            P.Sales.InvoiceRead, P.Sales.PaymentRecord, P.Purchasing.InvoiceRead, P.Purchasing.InvoiceCreate,
            P.Ai.CopilotAsk, P.Ai.DocumentUpload, P.Ai.DocumentConfirm, P.Hr.LeaveSubmit, P.Hr.AttendanceRecord
        ],
        [P.RoleNames.Employee] = [P.Hr.LeaveSubmit, P.Hr.AttendanceRecord]
    };
}

/// <summary>Pure function: roles + DepartmentScopes → the permission set the user really has.</summary>
public static class EffectivePermissions
{
    public static HashSet<string> Resolve(
        IEnumerable<(string RoleName, IReadOnlyCollection<string> Codes)> roles,
        IReadOnlyCollection<string> scopes)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (roleName, codes) in roles)
        {
            foreach (var code in codes)
            {
                // Only the Manager role is scope-gated (design 1.3: "Manager" + DepartmentScope).
                if (roleName == P.RoleNames.Manager
                    && RoleCatalog.ScopeIndex.TryGetValue(code, out var unlockedBy)
                    && !unlockedBy.Overlaps(scopes))
                    continue;

                result.Add(code);
            }
        }

        return result;
    }
}