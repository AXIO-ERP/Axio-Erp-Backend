namespace Nexora.Domain.Identity;

/// <summary>
/// The single list of permission codes (pattern: module.resource.action).
/// Codes marked [design] appear verbatim in Nexora System Design; the rest follow the same pattern.
/// </summary>
public static class Permissions
{
    public static class Identity
    {
        public const string UserRead = "identity.user.read";
        public const string UserCreate = "identity.user.create";
        public const string UserUpdate = "identity.user.update";
        public const string UserAssignRole = "identity.user.assignRole";
        public const string RoleRead = "identity.role.read";
        public const string RoleManage = "identity.role.manage";
        public const string PermissionRead = "identity.permission.read";
        public const string PermissionCreate = "identity.permission.create";
        public const string AuditRead = "identity.audit.read";
        public const string UserPermissionExceptionView = "identity.userPermissionException.view";
        public const string UserPermissionExceptionManage = "identity.userPermissionException.manage";
    }

    public static class Inventory
    {
        public const string ProductRead = "inventory.product.read";
        public const string ProductCreate = "inventory.product.create";   // [design]
        public const string ProductUpdate = "inventory.product.update";
        public const string CategoryRead = "inventory.category.read";
        public const string CategoryManage = "inventory.category.manage";
        public const string WarehouseRead = "inventory.warehouse.read";
        public const string WarehouseCreate = "inventory.warehouse.create";
        public const string WarehouseUpdate = "inventory.warehouse.update";
        public const string StockRead = "inventory.stock.read";
        public const string StockAdjust = "inventory.stock.adjust";
        public const string StockTransfer = "inventory.stock.transfer";
        public const string MovementRead = "inventory.movement.read";
    }

    public static class Purchasing
    {
        public const string SupplierRead = "purchasing.supplier.read";
        public const string SupplierManage = "purchasing.supplier.manage";
        public const string PrCreate = "purchasing.pr.create";            // [design]
        public const string PrRead = "purchasing.pr.read";
        public const string PrApprove = "purchasing.pr.approve";          // [design]
        public const string PoCreate = "purchasing.po.create";            // [design]
        public const string PoRead = "purchasing.po.read";
        public const string GrCreate = "purchasing.gr.create";            // [design]
        public const string GrRead = "purchasing.gr.read";
        public const string InvoiceCreate = "purchasing.invoice.create";  // [design]
        public const string InvoiceRead = "purchasing.invoice.read";
    }

    public static class Sales
    {
        public const string OrderCreate = "sales.order.create";           // [design]
        public const string OrderRead = "sales.order.read";
        public const string OrderConfirm = "sales.order.confirm";         // [design]
        public const string InvoiceCreate = "sales.invoice.create";       // [design]
        public const string InvoiceRead = "sales.invoice.read";
        public const string PaymentRecord = "sales.payment.record";       // [design]
    }

    public static class Crm
    {
        public const string CustomerRead = "crm.customer.read";
        public const string CustomerManage = "crm.customer.manage";
        public const string LeadRead = "crm.lead.read";
        public const string LeadManage = "crm.lead.manage";
        public const string OpportunityRead = "crm.opportunity.read";
        public const string OpportunityManage = "crm.opportunity.manage";
    }

    public static class Hr
    {
        public const string EmployeeViewAll = "hr.employee.viewAll";      // [design]
        public const string EmployeeManage = "hr.employee.manage";
        public const string AttendanceRecord = "hr.attendance.record";
        public const string AttendanceViewAll = "hr.attendance.viewAll";
        public const string LeaveSubmit = "hr.leave.submit";
        public const string LeaveApproveManager = "hr.leave.approve.manager";
        public const string LeaveApproveHr = "hr.leave.approve.hr";       // [design]
        public const string LeaveViewAll = "hr.leave.viewAll";
    }

    public static class Finance
    {
        public const string TransactionRead = "finance.transaction.read";
        public const string ExpenseCreate = "finance.expense.create";
        public const string ExpenseRead = "finance.expense.read";
        public const string ReportRead = "finance.report.read";
    }

    public static class Reports
    {
        public const string SalesRead = "reports.sales.read";
        public const string InventoryRead = "reports.inventory.read";
        public const string PurchasingRead = "reports.purchasing.read";
        public const string FinanceRead = "reports.finance.read";
        public const string HrRead = "reports.hr.read";
        public const string DashboardRead = "dashboard.executive.read";
    }

    public static class Ai
    {
        public const string CopilotAsk = "ai.copilot.ask";
        public const string ForecastRead = "ai.forecast.read";
        public const string ChurnRead = "ai.churn.read";
        public const string DocumentUpload = "ai.document.upload";
        public const string DocumentConfirm = "ai.document.confirm";
    }

    /// <summary>
    /// Security-administration permissions that may never be added to a user through an exception Grant.
    /// A Deny is always allowed. This closes the self-escalation path through the exception feature.
    /// </summary>
    public static IReadOnlySet<string> ProtectedFromGrant { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Identity.UserPermissionExceptionView,
        Identity.UserPermissionExceptionManage,
        Identity.RoleManage,
        Identity.PermissionCreate,
        Identity.UserAssignRole,
        Identity.UserCreate,
        Identity.UserUpdate,
        Identity.AuditRead
    };

    /// <summary>Every code above, discovered by reflection so the list can never drift from the constants.</summary>
    public static IReadOnlyList<string> All { get; } = typeof(Permissions)
        .GetNestedTypes()
        .SelectMany(t => t.GetFields())
        .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .OrderBy(c => c, StringComparer.Ordinal)
        .ToList();
}

public static class RoleNames
{
    public const string Admin = "Admin";
    public const string Ceo = "CEO";
    public const string Manager = "Manager";
    public const string Hr = "HR";
    public const string Sales = "Sales";
    public const string Warehouse = "Warehouse";
    public const string Purchasing = "Purchasing";
    public const string Finance = "Finance";
    public const string Employee = "Employee";

    public static readonly IReadOnlyList<string> BuiltIn =
        [Admin, Ceo, Manager, Hr, Sales, Warehouse, Purchasing, Finance, Employee];
}

/// <summary>DepartmentScope values for the Manager role (identity.UserScopes.ScopeCode).</summary>
public static class ScopeCodes
{
    public const string Sales = "Sales";
    public const string Purchasing = "Purchasing";
    public const string Warehouse = "Warehouse";
    public const string Finance = "Finance";

    public static readonly IReadOnlyList<string> Valid = [Sales, Purchasing, Warehouse, Finance];
}