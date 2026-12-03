namespace HotelPOS.Contracts.Security;

public static class Permissions
{
    public const string UsersManage = "users.manage";
    public const string RolesManage = "roles.manage";
    public const string SettingsManage = "settings.manage";
    public const string DevicesManage = "devices.manage";
    public const string AuditView = "audit.view";
    public const string BackupManage = "backup.manage";
    public const string ServerManage = "server.manage";

    public const string TablesView = "tables.view";
    public const string TablesOperate = "tables.operate";
    public const string TablesManage = "tables.manage";
    public const string FloorLayoutManage = "floor.layout.manage";

    public const string ReservationsView = "reservations.view";
    public const string ReservationsManage = "reservations.manage";

    public const string MenuView = "menu.view";
    public const string MenuManage = "menu.manage";
    public const string MenuAvailability = "menu.availability";

    // Waste and counted corrections of the kitchen stock (the count itself is set with MenuAvailability).
    public const string StockAdjust = "stock.adjust";

    public const string OrdersCreate = "orders.create";
    public const string OrdersEditAny = "orders.edit.any";
    public const string OrdersCancelAny = "orders.cancel.any";

    public const string KitchenView = "kitchen.view";
    public const string KitchenOperate = "kitchen.operate";

    // Phase 8: counter handover of takeaway/delivery food (BD-05) and recall of a Ready ticket. Like KitchenOperate they are never
    // implied for Admin (read-only monitoring), so a role must hold them explicitly.
    public const string KitchenHandover = "kitchen.handover";
    public const string KitchenRecall = "kitchen.recall";

    public const string BillingOperate = "billing.operate";
    public const string BillingDiscount = "billing.discount";
    public const string BillingVoid = "billing.void";
    public const string BillingRefund = "billing.refund";

    public const string ReportsView = "reports.view";

    public const string ShiftOperate = "shift.operate";
    public const string ShiftManage = "shift.manage";
    public const string DayEndRun = "dayend.run";

    public const string GstView = "gst.view";
    public const string PeriodClose = "period.close";

    public const string ExpensesView = "expenses.view";
    public const string ExpensesManage = "expenses.manage";

    public const string LicenseManage = "license.manage";
    public const string ImportRun = "import.run";

    // Permissions Admin never holds implicitly (kitchen workflow mutations); a user needs another role that grants them.
    public static IReadOnlySet<string> NotForAdmin { get; } = new HashSet<string>(StringComparer.Ordinal) { KitchenOperate, KitchenHandover, KitchenRecall };

    public static IReadOnlyList<string> All { get; } = new[]
    {
        UsersManage, RolesManage, SettingsManage, DevicesManage, AuditView, BackupManage, ServerManage,
        TablesView, TablesOperate, TablesManage, FloorLayoutManage,
        ReservationsView, ReservationsManage,
        MenuView, MenuManage, MenuAvailability, StockAdjust,
        OrdersCreate, OrdersEditAny, OrdersCancelAny,
        KitchenView, KitchenOperate, KitchenHandover, KitchenRecall,
        BillingOperate, BillingDiscount, BillingVoid, BillingRefund,
        ReportsView,
        ExpensesView, ExpensesManage,
        ShiftOperate, ShiftManage, DayEndRun,
        GstView, PeriodClose,
        LicenseManage, ImportRun,
    };
}

public sealed record RolePermissionsDto
{
    public int RoleId { get; init; }
    public string RoleName { get; init; } = string.Empty;
    public string? Description { get; init; }
    public bool IsSystem { get; init; }
    public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();

    // Permissions a system role cannot lose (shown locked in the editor); empty for custom roles.
    public IReadOnlyList<string> CorePermissions { get; init; } = Array.Empty<string>();
}

public sealed record UpdateRolePermissionsRequest
{
    public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();
    public bool ForceRelogin { get; init; }
}
