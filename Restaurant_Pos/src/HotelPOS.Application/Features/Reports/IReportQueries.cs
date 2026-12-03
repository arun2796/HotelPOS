using HotelPOS.Contracts.Reports;

namespace HotelPOS.Application.Features.Reports;

public sealed record ReportWindow(DateOnly From, DateOnly To, DateTime FromUtc, DateTime ToUtc, int ShiftMinutes);

public sealed record DashboardFigures
{
    public decimal TodaySales { get; init; }
    public int BillsToday { get; init; }
    public int OrdersToday { get; init; }
    public int OpenOrders { get; init; }
    public int ActiveTables { get; init; }
    public int TotalTables { get; init; }
    public int PendingKitchenTickets { get; init; }
    public int PendingBills { get; init; }
    public decimal AverageTicketMinutes { get; init; }
    public int ReservationsToday { get; init; }
    public decimal ExpensesToday { get; init; }
}

// Phase 22 F4: live expenses summed per category for a range of business days (ExpenseDate is a calendar date, so the
// range is From..To inclusive with no shift).
public sealed record ExpenseCategoryTotal
{
    public string Category { get; init; } = string.Empty;
    public decimal Amount { get; init; }
}

// Phase 22 P4: one user with an open cash shift and/or active (non-final) orders; roles are comma-joined by the query.
public sealed record StaffDutyRow
{
    public int UserId { get; init; }
    public string UserName { get; init; } = string.Empty;
    public string Roles { get; init; } = string.Empty;
    public bool HasOpenShift { get; init; }
    public string? ShiftDeviceName { get; init; }
    public int ActiveOrders { get; init; }
}

public sealed record WaiterFigures
{
    public int OrdersToday { get; init; }
    public int OpenOrders { get; init; }
    public decimal SalesToday { get; init; }
    public int TablesServing { get; init; }
    public int CoversToday { get; init; }
}

// SQL lives in Infrastructure (ReportQueries); every method aggregates in the database.
public interface IReportQueries
{
    Task<IReadOnlyList<StaffDutyRow>> StaffDutyAsync(CancellationToken cancellationToken);

    Task<DashboardFigures> DashboardAsync(ReportWindow today, CancellationToken cancellationToken);

    Task<IReadOnlyList<DashboardTopItem>> TopItemsAsync(ReportWindow window, int count, CancellationToken cancellationToken);

    Task<WaiterFigures> WaiterDashboardAsync(ReportWindow today, int waiterId, CancellationToken cancellationToken);

    Task<IReadOnlyList<DailySalesRowDto>> DailySalesAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<HourlySalesRowDto>> HourlySalesAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<MonthlySalesRowDto>> MonthlySalesAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<ItemSalesRowDto>> ItemSalesAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<CategorySalesRowDto>> CategorySalesAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<PaymentSummaryRowDto>> PaymentsAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<CancelledOrderRowDto>> CancellationsAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<DiscountRowDto>> DiscountsAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<TaxCollectionRowDto>> TaxesAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExpenseCategoryTotal>> ExpensesByCategoryAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<WaiterPerformanceRowDto>> WaitersAsync(ReportWindow window, CancellationToken cancellationToken);

    Task<IReadOnlyList<KitchenPerformanceRowDto>> KitchenAsync(ReportWindow window, int lateMinutes, CancellationToken cancellationToken);

    Task<IReadOnlyList<FloorPerformanceRowDto>> FloorPerformanceAsync(ReportWindow window, CancellationToken cancellationToken);

    // RPT-007: open bills and issued invoices with a balance, created before the window ends; oldest first.
    Task<IReadOnlyList<OutstandingBillRowDto>> OutstandingAsync(ReportWindow window, DateTime nowUtc, CancellationToken cancellationToken);

    // SHF-007 / BD-25: net shortage (negative) or excess (positive) posted by the shifts whose business day is inside the window.
    Task<decimal> CashAdjustmentsAsync(ReportWindow window, CancellationToken cancellationToken);

    // RPT-002 / RPT-008: how the invoice-day sales of one business day relate to its payment-day collections and to its shifts.
    Task<DayEndReconciliationFigures> DayEndReconciliationAsync(ReportWindow day, CancellationToken cancellationToken);
}

public sealed record DayEndReconciliationFigures
{
    public decimal CollectedOnTodaysInvoices { get; init; }
    public decimal CollectedOnEarlierInvoices { get; init; }
    public decimal CollectedOnLaterInvoices { get; init; }
    public decimal CollectedOnBillsWithoutInvoice { get; init; }
    public decimal RefundsToday { get; init; }
    public decimal ReversalsToday { get; init; }
    public decimal NetCollections { get; init; }
    public decimal UnpaidOnTodaysInvoices { get; init; }
    public decimal ShiftsNet { get; init; }
    public decimal ShiftsNetOutsideWindow { get; init; }
    public decimal OtherDaysShiftsNetInWindow { get; init; }
    public decimal OutsideAnyShiftNet { get; init; }
}
