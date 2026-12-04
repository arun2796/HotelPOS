using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Admin;

public sealed record SettingDto
{
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
    public SettingDataType DataType { get; init; }
    public string? Description { get; init; }
    public bool IsPublic { get; init; }
}

public sealed record SettingValue
{
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

public sealed record UpdateSettingsRequest
{
    public IReadOnlyList<SettingValue> Items { get; init; } = Array.Empty<SettingValue>();
}

public sealed record SystemInfoDto
{
    public string RestaurantName { get; init; } = string.Empty;
    public string ApiVersion { get; init; } = string.Empty;
    public string MinClientVersion { get; init; } = string.Empty;

    // The newest terminal installer this server hosts under /updates/; null when none was published.
    public ClientUpdateInfo? ClientUpdate { get; init; }
    public DateTime ServerTimeUtc { get; init; }
}

public static class SettingKeys
{
    public const string RestaurantName = "RestaurantName";
    public const string Address = "Address";
    public const string Phone = "Phone";
    public const string Gstin = "Gstin";
    public const string CurrencySymbol = "CurrencySymbol";
    public const string InvoicePrefix = "InvoicePrefix";
    public const string InvoiceResetPolicy = "InvoiceResetPolicy";
    public const string RoundOffTotals = "RoundOffTotals";
    public const string BusinessDayStartTime = "BusinessDayStartTime";
    public const string KitchenWarnMinutes = "KitchenWarnMinutes";
    public const string DayEndReminderTime = "DayEndReminderTime";
    public const string KitchenLateMinutes = "KitchenLateMinutes";
    public const string AutoCloseOnFullPayment = "AutoCloseOnFullPayment";
    public const string ReceiptFooter = "ReceiptFooter";
    public const string MenuVersion = "MenuVersion";
    public const string TaxSplitDisplay = "TaxSplitDisplay";
    public const string AllowAnyWaiterToEditOrders = "AllowAnyWaiterToEditOrders";
    public const string MaxCashierDiscountPercent = "MaxCashierDiscountPercent";
    public const string AllowBillBeforeReady = "AllowBillBeforeReady";
    public const string PrintInvoiceCopies = "PrintInvoiceCopies";
    public const string KotShowPrices = "KotShowPrices";
    public const string DefaultPackagingCharge = "DefaultPackagingCharge";
    public const string ReservationGraceMinutes = "ReservationGraceMinutes";
    public const string LockoutThreshold = "LockoutThreshold";
    public const string AuditRetentionDays = "AuditRetentionDays";
    public const string LockoutMinutes = "LockoutMinutes";

    // Password rule (Phase 9): minimum length (8 to 100) and which kinds of characters are required.
    public const string PasswordMinLength = "PasswordMinLength";
    public const string PasswordRequireLetter = "PasswordRequireLetter";
    public const string PasswordRequireDigit = "PasswordRequireDigit";
    public const string PasswordRequireUpperAndLower = "PasswordRequireUpperAndLower";
    public const string PasswordRequireSymbol = "PasswordRequireSymbol";

    // Phase 14: print templates and PDFs.
    public const string UpiVpa = "UpiVpa";
    public const string UpiPayeeName = "UpiPayeeName";
    public const string LogoFile = "LogoFile";
    public const string PdfPaper = "PdfPaper";
    public const string DefaultSacCode = "DefaultSacCode";

    // Phase 15: GST returns. Inter-state B2C invoices above this value are B2CL (GSTR-1 table 5).
    public const string GstB2clThreshold = "GstB2clThreshold";

    public const string BackupEnabled = "BackupEnabled";
    public const string BackupTime = "BackupTime";
    public const string BackupRetentionDays = "BackupRetentionDays";
    public const string BackupPath = "BackupPath";

    public const string CashVarianceApprovalLimit = "CashVarianceApprovalLimit";
    public const string CashPayOutApprovalLimit = "CashPayOutApprovalLimit";
    public const string CashBlindCount = "CashBlindCount";

    // Phase 10 (BD-06, BD-07, BD-11, BD-24): per-cashier drawer, shift for every payment method, invoice period, business time zone.
    public const string CashSharedDrawer = "Cash.SharedDrawer";
    public const string CashRequireShiftForNonCash = "Cash.RequireShiftForNonCash";

    // UTC instant (ISO 8601) from which payments carry their shift id; older rows keep the device-and-time-window match. Empty = no cut-over yet.
    public const string CashAttributionCutoverUtc = "Cash.AttributionCutoverUtc";
    public const string BillingInvoiceResetPeriod = "Billing.InvoiceResetPeriod";
    public const string BusinessTimeZoneId = "Business.TimeZoneId";
    public const string ShowChairColumnOnBill = "ShowChairColumnOnBill";

    // Phase 4 (BD-01, BD-02): when chairs are released, how long a paid group may keep sitting, whether a cleaning step is
    // needed, and how long an unsent draft may hold chairs.
    public const string FloorReleaseChairsOn = "Floor.ReleaseChairsOn";
    public const string FloorPaidSeatedReleaseMinutes = "Floor.PaidSeatedReleaseMinutes";
    public const string FloorCleaningRequired = "Floor.CleaningRequired";
    public const string FloorDraftHoldMinutes = "Floor.DraftHoldMinutes";

    // Phase 8 (KT3, KT4, KIT-005, KIT-008): a New/Preparing ticket older than DelayMinutes is flagged delayed; a Ready ticket nobody
    // collected for PickupReminderMinutes re-pings the waiter and managers; takeaway/delivery food may be handed over at the counter;
    // a recall may need a manager.
    public const string KitchenDelayMinutes = "Kitchen.DelayMinutes";
    public const string KitchenPickupReminderMinutes = "Kitchen.PickupReminderMinutes";
    public const string KitchenAllowCounterHandover = "Kitchen.AllowCounterHandover";
    public const string KitchenRecallNeedsApproval = "Kitchen.RecallNeedsApproval";

    // Phase 11 (BD-22, STK-006): the tax a new menu item gets when an import row leaves Tax blank. 0 = none set, then such a row is refused.
    public const string DefaultTaxId = "Billing.DefaultTaxId";

    // Phase 12 (SEC-001): false = transition (a terminal without a device secret still signs in once and is enrolled, a login without a
    // terminal is allowed); true = enforced (a terminal must present its secret; new terminals are enrolled only when an administrator signs in on them).
    public const string DeviceCredentialsEnforced = "Security.DeviceCredentialsEnforced";
}
