using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Reports;

namespace HotelPOS.Contracts.Cash;

public static class CashLimits
{
    public const int LabelMaxLength = 20;
    public const int ReasonMaxLength = 300;
    public const int ReferenceMaxLength = 100;
    public const int MethodMaxLength = 40;
    public const int MaxQuantity = 100_000;
    public const int MaxDenominations = 40;
    public const decimal MaxDenominationValue = 100_000m;
    public const decimal MaxAmount = 10_000_000m;
}

public sealed record DenominationDto
{
    public int Id { get; init; }
    public decimal Value { get; init; }
    public string Label { get; init; } = string.Empty;
    public DenominationKind Kind { get; init; }
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }
}

// Id null adds a denomination; a denomination missing from the list is left as it is (they are never deleted).
public sealed record DenominationInput
{
    public int? Id { get; init; }
    public decimal Value { get; init; }
    public string Label { get; init; } = string.Empty;
    public DenominationKind Kind { get; init; } = DenominationKind.Note;
    public int SortOrder { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record SaveDenominationsRequest
{
    public IReadOnlyList<DenominationInput> Items { get; init; } = Array.Empty<DenominationInput>();
}

public sealed record DenominationCountDto
{
    public int DenominationId { get; init; }
    public int Quantity { get; init; }
}

public sealed record CountedDenominationDto
{
    public int DenominationId { get; init; }
    public string Label { get; init; } = string.Empty;
    public decimal Value { get; init; }
    public int Quantity { get; init; }
    public decimal Amount { get; init; }
}

public sealed record OpenShiftRequest
{
    public IReadOnlyList<DenominationCountDto> Counts { get; init; } = Array.Empty<DenominationCountDto>();
}

public sealed record CashShiftDto
{
    public int Id { get; init; }
    public Guid DeviceId { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public DateOnly BusinessDay { get; init; }
    public int CashierUserId { get; init; }
    public string CashierName { get; init; } = string.Empty;
    public CashShiftStatus Status { get; init; }
    public DateTime OpenedAtUtc { get; init; }
    public string OpenedByName { get; init; } = string.Empty;
    public decimal FloatAmount { get; init; }
    public DateTime? ClosedAtUtc { get; init; }
    public string? ClosedByName { get; init; }

    // Null while a blind count hides it from the cashier.
    public decimal? ExpectedCash { get; init; }
    public decimal? CountedCash { get; init; }
    public decimal? Variance { get; init; }
    public string? VarianceReason { get; init; }
    public string? VarianceApprovedByName { get; init; }
    public bool BlindCount { get; init; }
    public int? HandedOverToShiftId { get; init; }
    public string? ForcedReason { get; init; }
    public decimal CashCollections { get; init; }
    public decimal CashRefunds { get; init; }
    public decimal NetCash { get; init; }
    public decimal UpiCollections { get; init; }
    public decimal UpiRefunds { get; init; }
    public decimal NetUpi { get; init; }
    public decimal CardCollections { get; init; }
    public decimal CardRefunds { get; init; }
    public decimal NetCard { get; init; }
    public decimal OtherCollections { get; init; }
    public decimal OtherRefunds { get; init; }
    public decimal NetOther { get; init; }
    public decimal TotalCollections { get; init; }
    public decimal TotalRefunds { get; init; }
    public decimal NetTotalCollections { get; init; }
    public decimal PayIns { get; init; }
    public decimal PayOuts { get; init; }
    public decimal TillVouchers { get; init; }
    public decimal? UpiReconciledAmount { get; init; }
    public decimal? CardReconciledAmount { get; init; }
    public decimal? UpiVariance { get; init; }
    public decimal? CardVariance { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record CashMovementDto
{
    public int Id { get; init; }
    public int ShiftId { get; init; }
    public CashMovementType Type { get; init; }
    public decimal Amount { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string? ApprovedByName { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public string CreatedByName { get; init; } = string.Empty;
}

public sealed record AddCashMovementRequest
{
    public CashMovementType Type { get; init; }
    public decimal Amount { get; init; }
    public string Reason { get; init; } = string.Empty;
    public ManagerApprovalDto? Approval { get; init; }
}

// Phase 10 (PAY-005): what the cashier says was received for one non-cash method at close.
public sealed record MethodReconciliationDto
{
    public int PaymentMethodId { get; init; }
    public decimal Amount { get; init; }
}

// Phase 10 (PAY-005): what the system expected for the method, what was counted and the difference. Stored with the close.
public sealed record ShiftMethodReconciliationDto
{
    public int PaymentMethodId { get; init; }
    public string Method { get; init; } = string.Empty;
    public decimal Expected { get; init; }
    public decimal Counted { get; init; }
    public decimal Variance { get; init; }
}

// Phase 10 (SHF-007): a shortage or excess posted when a shift closes with a variance; a reopen posts the opposite amount.
public sealed record CashAdjustmentDto
{
    public int Id { get; init; }
    public int ShiftId { get; init; }
    public decimal Amount { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string? ApprovedByName { get; init; }
    public DateTime AtUtc { get; init; }
}

// Phase 10 (SHF-008): a bill the cashier is still handling when the shift is counted. A warning, never a block.
public sealed record ShiftWarningDto
{
    public int BillId { get; init; }
    public string? InvoiceNumber { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

public sealed record ShiftPaymentRowDto
{
    // Phase 10 (PAY-005): lets a client send a count for any method, not only UPI and card.
    public int PaymentMethodId { get; init; }

    public string Method { get; init; } = string.Empty;
    public string MethodCode { get; init; } = string.Empty;
    public bool IsCash { get; init; }
    public int Payments { get; init; }
    public decimal Amount { get; init; }
    public int Refunds { get; init; }
    public decimal RefundAmount { get; init; }
    public decimal Net { get; init; }
}

// The X report (shift so far, nothing reset) and, once the shift is closed, the Z report (IsFinal).
public sealed record ShiftReportDto
{
    public CashShiftDto Shift { get; init; } = new();
    public bool IsFinal { get; init; }
    public DateTime GeneratedAtUtc { get; init; }
    public string RestaurantName { get; init; } = string.Empty;
    public string CurrencySymbol { get; init; } = string.Empty;
    public decimal FloatAmount { get; init; }
    public decimal CashSales { get; init; }
    public decimal CashRefunds { get; init; }
    public decimal PayIns { get; init; }
    public decimal PayOuts { get; init; }
    public decimal TillVouchers { get; init; }

    // A blind count hides the cash takings from the cashier until the drawer is counted.
    public bool CashHidden { get; init; }
    public decimal? ExpectedCash { get; init; }
    public decimal? CountedCash { get; init; }
    public decimal? Variance { get; init; }
    public decimal TotalCollections { get; init; }
    public decimal TotalRefunds { get; init; }
    public decimal NetCollections { get; init; }
    public decimal? UpiReconciledAmount { get; init; }
    public decimal? CardReconciledAmount { get; init; }
    public decimal? UpiVariance { get; init; }
    public decimal? CardVariance { get; init; }
    public IReadOnlyList<ShiftPaymentRowDto> Payments { get; init; } = Array.Empty<ShiftPaymentRowDto>();
    public IReadOnlyList<CashMovementDto> Movements { get; init; } = Array.Empty<CashMovementDto>();
    public IReadOnlyList<CountedDenominationDto> OpeningCount { get; init; } = Array.Empty<CountedDenominationDto>();
    public IReadOnlyList<CountedDenominationDto> ClosingCount { get; init; } = Array.Empty<CountedDenominationDto>();

    // Phase 10: per-method reconciliation (PAY-005), adjustments (SHF-007), warnings about bills still in hand (SHF-008).
    public IReadOnlyList<ShiftMethodReconciliationDto> MethodReconciliations { get; init; } = Array.Empty<ShiftMethodReconciliationDto>();
    public IReadOnlyList<CashAdjustmentDto> Adjustments { get; init; } = Array.Empty<CashAdjustmentDto>();
    public IReadOnlyList<ShiftWarningDto> Warnings { get; init; } = Array.Empty<ShiftWarningDto>();

    // Phase 10 (SHF-004): the figures come from the snapshot taken at close, not from a live recount.
    public bool FromSnapshot { get; init; }
}

public sealed record CloseShiftRequest
{
    public IReadOnlyList<DenominationCountDto> Counts { get; init; } = Array.Empty<DenominationCountDto>();
    public string? VarianceReason { get; init; }
    public ManagerApprovalDto? Approval { get; init; }
    public decimal? UpiReconciledAmount { get; init; }
    public decimal? CardReconciledAmount { get; init; }
    // Phase 10 (PAY-005): the counted amount of any other non-cash method (wallet, voucher), by payment method id. UPI and card may keep using the two fields above.
    public IReadOnlyList<MethodReconciliationDto> MethodReconciliations { get; init; } = Array.Empty<MethodReconciliationDto>();
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record HandOverShiftRequest
{
    public IReadOnlyList<DenominationCountDto> Counts { get; init; } = Array.Empty<DenominationCountDto>();
    public string? VarianceReason { get; init; }
    public ManagerApprovalDto? Approval { get; init; }
    public int NextCashierUserId { get; init; }
    public decimal? UpiReconciledAmount { get; init; }
    public decimal? CardReconciledAmount { get; init; }
    // Phase 10 (PAY-005): the counted amount of any other non-cash method (wallet, voucher), by payment method id. UPI and card may keep using the two fields above.
    public IReadOnlyList<MethodReconciliationDto> MethodReconciliations { get; init; } = Array.Empty<MethodReconciliationDto>();
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record HandOverResultDto
{
    public ShiftReportDto Closed { get; init; } = new();
    public CashShiftDto Next { get; init; } = new();
}

public sealed record ForceCloseShiftRequest
{
    public IReadOnlyList<DenominationCountDto> Counts { get; init; } = Array.Empty<DenominationCountDto>();
    public string Reason { get; init; } = string.Empty;
    public decimal? UpiReconciledAmount { get; init; }
    public decimal? CardReconciledAmount { get; init; }
    // Phase 10 (PAY-005): the counted amount of any other non-cash method (wallet, voucher), by payment method id. UPI and card may keep using the two fields above.
    public IReadOnlyList<MethodReconciliationDto> MethodReconciliations { get; init; } = Array.Empty<MethodReconciliationDto>();
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record ReopenShiftRequest
{
    public string Reason { get; init; } = string.Empty;
    public ManagerApprovalDto? Approval { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record CashierDto
{
    public int UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string? OpenShiftDevice { get; init; }
}

public sealed record ShiftListQuery
{
    public DateOnly? Day { get; init; }
}

public static class DayEndCheckCodes
{
    public const string OpenOrders = "OPEN_ORDERS";
    public const string UnpaidBills = "UNPAID_BILLS";
    public const string OpenShifts = "OPEN_SHIFTS";
    public const string OpenKitchenTickets = "OPEN_KITCHEN_TICKETS";

    // Paid groups still holding chairs (never marked Departed): left alone they show as seated on the next business day.
    public const string SeatedGuests = "SEATED_GUESTS";

    public static IReadOnlyList<string> All { get; } = new[] { OpenOrders, UnpaidBills, OpenShifts, OpenKitchenTickets, SeatedGuests };
}

public sealed record DayEndCheckItemDto
{
    public string Code { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public int Count { get; init; }
    public IReadOnlyList<string> Details { get; init; } = Array.Empty<string>();
}

public sealed record DayEndPaymentRowDto
{
    public string Method { get; init; } = string.Empty;
    public int Payments { get; init; }
    public decimal Amount { get; init; }
    public decimal RefundAmount { get; init; }
    public decimal Net { get; init; }
}

public sealed record DayEndShiftRowDto
{
    [NoTotal]
    public int ShiftId { get; init; }
    public string DeviceName { get; init; } = string.Empty;
    public string CashierName { get; init; } = string.Empty;
    public CashShiftStatus Status { get; init; }
    public decimal FloatAmount { get; init; }
    public decimal? ExpectedCash { get; init; }
    public decimal? CountedCash { get; init; }
    public decimal? Variance { get; init; }
    public string? VarianceReason { get; init; }
    public decimal CashNet { get; init; }
    public decimal UpiNet { get; init; }
    public decimal CardNet { get; init; }
    public decimal OtherNet { get; init; }
    public decimal TotalNet { get; init; }
    public decimal? UpiVariance { get; init; }
    public decimal? CardVariance { get; init; }
}

public sealed record NonTillCollectionDto
{
    [NoTotal]
    public int Id { get; init; }
    public DateOnly BusinessDay { get; init; }
    public string Method { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string? Reference { get; init; }
    public string? Note { get; init; }
    public string RecordedByName { get; init; } = string.Empty;
    public DateTime RecordedAtUtc { get; init; }
}

public sealed record AddNonTillCollectionRequest
{
    public string Method { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string? Reference { get; init; }
    public string? Note { get; init; }
}

// The day's totals: shown by the wizard and stored with the close as its snapshot.
public sealed record DayEndSummaryDto
{
    public int Bills { get; init; }
    public decimal GrossSales { get; init; }
    public decimal Discounts { get; init; }
    public decimal Tax { get; init; }
    public decimal Refunds { get; init; }
    public decimal NetSales { get; init; }
    public IReadOnlyList<DayEndPaymentRowDto> Payments { get; init; } = Array.Empty<DayEndPaymentRowDto>();
    public IReadOnlyList<NonTillCollectionDto> NonTillCollections { get; init; } = Array.Empty<NonTillCollectionDto>();
    public decimal NonTillTotal { get; init; }
    public IReadOnlyList<DayEndShiftRowDto> Shifts { get; init; } = Array.Empty<DayEndShiftRowDto>();
    public decimal CashVariance { get; init; }

    // Phase 18 (RPT-002/008, SHF-007): shortage (negative) or excess (positive) postings of this day's shifts, and how the day's
    // sales (invoice day) and collections (payment day) fit together. Null/empty on snapshots stored before Phase 18.
    public decimal CashAdjustmentsTotal { get; init; }
    public IReadOnlyList<DayEndAdjustmentRowDto> Adjustments { get; init; } = Array.Empty<DayEndAdjustmentRowDto>();
    public DayEndReconciliationDto? Reconciliation { get; init; }

    // Phase 49 (BD-30): money taken or returned with no shift (the manager no-shift override), for the manager to read before closing.
    public IReadOnlyList<DayEndExceptionRowDto> Exceptions { get; init; } = Array.Empty<DayEndExceptionRowDto>();
}

public sealed record DayEndAdjustmentRowDto
{
    [NoTotal]
    public int ShiftId { get; init; }

    public string CashierName { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string Reason { get; init; } = string.Empty;
    public DateTime AtUtc { get; init; }
}

// RPT-002 / RPT-008 / BD-09. Sales are recognised on the invoice day, collections on the payment day, so the two differ by
// (a) money taken today for invoices of earlier days, (b) money taken on bills that have no invoice yet, (c) invoices of today
// still unpaid, (d) refunds and reversals. Every figure here is a sum over the day's payment window (cut-off aware) except where noted.
public sealed record DayEndReconciliationDto
{
    // Payments that are not refunds/reversals, by when their bill was invoiced.
    public decimal CollectedOnTodaysInvoices { get; init; }
    public decimal CollectedOnEarlierInvoices { get; init; }
    public decimal CollectedOnLaterInvoices { get; init; }
    public decimal CollectedOnBillsWithoutInvoice { get; init; }

    // Money returned today (negative payment rows) as positive magnitudes.
    public decimal RefundsToday { get; init; }
    public decimal ReversalsToday { get; init; }

    // Sum of the payments report's Net column; equals the four collected figures minus refunds and reversals.
    public decimal NetCollections { get; init; }

    // Balance still due on invoices dated today (live, so it changes when they are paid later).
    public decimal UnpaidOnTodaysInvoices { get; init; }

    // RPT-008: collections by shift (ShiftId) versus by payment time.
    public decimal ShiftsNet { get; init; }
    public decimal ShiftsNetOutsideWindow { get; init; }
    public decimal OtherDaysShiftsNetInWindow { get; init; }
    public decimal OutsideAnyShiftNet { get; init; }
}

public sealed record DayEndPrecheckDto
{
    public DateOnly BusinessDay { get; init; }
    public DateOnly DefaultDay { get; init; }
    public BusinessDayStatus? Status { get; init; }
    public IReadOnlyList<DayEndCheckItemDto> BlockingItems { get; init; } = Array.Empty<DayEndCheckItemDto>();
    public DayEndSummaryDto Summary { get; init; } = new();
}

public sealed record DayEndOverrideDto
{
    public string Code { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
}

public sealed record RunDayEndRequest
{
    public DateOnly? BusinessDay { get; init; }
    public IReadOnlyList<DayEndOverrideDto> Overrides { get; init; } = Array.Empty<DayEndOverrideDto>();
}

public sealed record DayEndResultDto
{
    public DateOnly BusinessDay { get; init; }
    public DateTime ClosedAtUtc { get; init; }
    public string BackupFile { get; init; } = string.Empty;
    public string? PackFolder { get; init; }
    public IReadOnlyList<string> PackFiles { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public DayEndSummaryDto Summary { get; init; } = new();
}

public sealed record DayEndOverrideRecordDto
{
    public string Code { get; init; } = string.Empty;
    public int Count { get; init; }
    public string Reason { get; init; } = string.Empty;
}

public sealed record BusinessDayCloseDto
{
    public DateOnly BusinessDay { get; init; }
    public BusinessDayStatus Status { get; init; }
    public DateTime ClosedAtUtc { get; init; }
    public string ClosedByName { get; init; } = string.Empty;
    public string? BackupFile { get; init; }
    public string? PackFolder { get; init; }
    public IReadOnlyList<DayEndOverrideRecordDto> Overrides { get; init; } = Array.Empty<DayEndOverrideRecordDto>();
    public DayEndSummaryDto Summary { get; init; } = new();
    public DateTime? ReopenedAtUtc { get; init; }
    public string? ReopenedByName { get; init; }
    public string? ReopenReason { get; init; }
}

public sealed record ReopenDayRequest
{
    public string Reason { get; init; } = string.Empty;
    public ManagerApprovalDto? Approval { get; init; }
}

// Phase 49 (BD-30): one payment, refund or reversal recorded without an open shift (an audited manager override).
public sealed record DayEndExceptionRowDto
{
    [NoTotal]
    public int PaymentId { get; init; }

    [NoTotal]
    public int BillId { get; init; }

    public string BillLabel { get; init; } = string.Empty;
    public string Method { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string CashierName { get; init; } = string.Empty;
    public string? ApprovedByName { get; init; }
    public DateTime AtUtc { get; init; }
}
