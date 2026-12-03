using HotelPOS.Application.Features.Reports;
using HotelPOS.Contracts.Reports;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Infrastructure.Persistence;

// Raw SQL on purpose: the business-day shift and FILTER aggregates have no clean LINQ equivalent, and every
// report must aggregate inside PostgreSQL. Statuses are the enum numbers from HotelPOS.Contracts.Enums.
public sealed class ReportQueries : IReportQueries
{
    private const int BillSettled = 3;
    private const int VoidedPayment = 3;
    private const int OrderCancelled = 11;

    private readonly AppDbContext _db;

    public ReportQueries(AppDbContext db)
    {
        _db = db;
    }

    public async Task<DashboardFigures> DashboardAsync(ReportWindow today, CancellationToken cancellationToken) =>
        (await _db.Database.SqlQuery<DashboardFigures>($"""
            SELECT
              -- Refunds count on the day they were paid back (SHF-005); reversals of a mistaken payment are not refunds of a sale.
              ((SELECT COALESCE(SUM("GrandTotal"), 0) FROM "Bills"
                 WHERE "Status" = {BillSettled} AND "SettledAt" >= {today.FromUtc} AND "SettledAt" < {today.ToUtc})
               + (SELECT COALESCE(SUM("Amount"), 0) FROM "Payments"
                 WHERE "RefundOfPaymentId" IS NOT NULL AND NOT "IsReversal" AND "Status" <> {VoidedPayment}
                   AND "PaidAt" >= {today.FromUtc} AND "PaidAt" < {today.ToUtc})) AS "TodaySales",
              (SELECT COUNT(*) FROM "Bills"
                 WHERE "Status" = {BillSettled} AND "SettledAt" >= {today.FromUtc} AND "SettledAt" < {today.ToUtc})::int AS "BillsToday",
              (SELECT COUNT(*) FROM "Orders" WHERE "SubmittedAt" >= {today.FromUtc} AND "SubmittedAt" < {today.ToUtc})::int AS "OrdersToday",
              (SELECT COUNT(*) FROM "Orders" WHERE "Status" NOT IN (9, 10, 11))::int AS "OpenOrders",
              (SELECT COUNT(*) FROM "Tables" WHERE "IsActive" AND "Status" NOT IN (1, 7))::int AS "ActiveTables",
              (SELECT COUNT(*) FROM "Tables" WHERE "IsActive")::int AS "TotalTables",
              (SELECT COUNT(*) FROM "KitchenOrders" WHERE "Status" IN (1, 2, 3, 4))::int AS "PendingKitchenTickets",
              (SELECT COUNT(*) FROM "Bills" WHERE "Status" IN (1, 2))::int AS "PendingBills",
              (SELECT ROUND(COALESCE(AVG(EXTRACT(EPOCH FROM ("ReadyAt" - "CreatedAt")) / 60), 0)::numeric, 1) FROM "KitchenOrders"
                 WHERE "ReadyAt" IS NOT NULL AND "CreatedAt" >= {today.FromUtc} AND "CreatedAt" < {today.ToUtc}) AS "AverageTicketMinutes",
              (SELECT COUNT(*) FROM "Reservations"
                 WHERE "Status" = 1 AND "StartTimeUtc" >= {today.FromUtc} AND "StartTimeUtc" < {today.ToUtc})::int AS "ReservationsToday",
              (SELECT COALESCE(SUM("Amount"), 0) FROM "Expenses"
                 WHERE NOT "IsVoid" AND "ExpenseDate" = {today.From}) AS "ExpensesToday"
            """).ToListAsync(cancellationToken)).Single();

    // Phase 22 P4: users with an open cash shift (status 1) and/or orders not yet completed or cancelled (not 9, 10, 11).
    public async Task<IReadOnlyList<StaffDutyRow>> StaffDutyAsync(CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<StaffDutyRow>($"""
            SELECT u."Id" AS "UserId", u."DisplayName" AS "UserName",
                   COALESCE((SELECT string_agg(r."Name", ',' ORDER BY r."Name") FROM "UserRoles" ur JOIN "Roles" r ON r."Id" = ur."RoleId"
                               WHERE ur."UserId" = u."Id"), '') AS "Roles",
                   EXISTS (SELECT 1 FROM "CashShifts" s WHERE s."CashierUserId" = u."Id" AND s."Status" = 1) AS "HasOpenShift",
                   (SELECT d."Name" FROM "CashShifts" s JOIN "Devices" d ON d."Id" = s."DeviceId"
                      WHERE s."CashierUserId" = u."Id" AND s."Status" = 1 ORDER BY s."OpenedAt" DESC LIMIT 1) AS "ShiftDeviceName",
                   (SELECT COUNT(*) FROM "Orders" o WHERE o."WaiterId" = u."Id" AND o."Status" NOT IN (9, 10, 11))::int AS "ActiveOrders"
            FROM "Users" u
            WHERE EXISTS (SELECT 1 FROM "CashShifts" s WHERE s."CashierUserId" = u."Id" AND s."Status" = 1)
               OR EXISTS (SELECT 1 FROM "Orders" o WHERE o."WaiterId" = u."Id" AND o."Status" NOT IN (9, 10, 11))
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<DashboardTopItem>> TopItemsAsync(ReportWindow window, int count, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<DashboardTopItem>($"""
            SELECT bi."ItemName" AS "ItemName", SUM(bi."Quantity")::int AS "Quantity", SUM(bi."LineSubtotal") AS "Amount"
            FROM "BillItems" bi
            JOIN "Bills" b ON b."Id" = bi."BillId"
            LEFT JOIN "OrderItems" oi ON oi."Id" = bi."OrderItemId"
            WHERE b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
              AND COALESCE(oi."IsShareLine", FALSE) = FALSE
            GROUP BY bi."ItemName"
            ORDER BY "Quantity" DESC, "Amount" DESC
            LIMIT {count}
            """).ToListAsync(cancellationToken);

    public async Task<WaiterFigures> WaiterDashboardAsync(ReportWindow today, int waiterId, CancellationToken cancellationToken) =>
        (await _db.Database.SqlQuery<WaiterFigures>($"""
            SELECT
              (SELECT COUNT(*) FROM "Orders" WHERE "WaiterId" = {waiterId} AND "SubmittedAt" >= {today.FromUtc} AND "SubmittedAt" < {today.ToUtc})::int AS "OrdersToday",
              (SELECT COUNT(*) FROM "Orders" WHERE "WaiterId" = {waiterId} AND "Status" NOT IN (9, 10, 11))::int AS "OpenOrders",
              (SELECT COALESCE(SUM("GrandTotal" - "RefundedAmount"), 0) FROM "Bills"
                 WHERE "WaiterId" = {waiterId} AND "Status" = {BillSettled} AND "SettledAt" >= {today.FromUtc} AND "SettledAt" < {today.ToUtc}) AS "SalesToday",
              (SELECT COUNT(DISTINCT COALESCE(t."MergedIntoTableId", t."Id"))
                 FROM "Orders" o
                 JOIN "Tables" t ON t."Id" = o."TableId"
                 WHERE o."WaiterId" = {waiterId}
                   AND o."Status" NOT IN (9, 10, 11)
                   AND t."IsActive" = TRUE
                   AND t."Status" <> {(int)HotelPOS.Contracts.Enums.TableStatus.Available})::int AS "TablesServing",
              (SELECT COALESCE(SUM("GuestCount"), 0) FROM "Orders"
                 WHERE "WaiterId" = {waiterId} AND "SubmittedAt" >= {today.FromUtc} AND "SubmittedAt" < {today.ToUtc})::int AS "CoversToday"
            """).ToListAsync(cancellationToken)).Single();

    public async Task<IReadOnlyList<DailySalesRowDto>> DailySalesAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<DailySalesRowDto>($"""
            WITH s AS (
              SELECT ((b."SettledAt" + make_interval(mins => {window.ShiftMinutes})) AT TIME ZONE 'UTC')::date AS k,
                     COUNT(*)::int AS bills,
                     COALESCE(SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 0)::int AS covers,
                     COALESCE(SUM(b."Subtotal"), 0) AS subtotal,
                     COALESCE(SUM(b."DiscountAmount"), 0) AS discounts,
                     COALESCE(SUM(b."TaxAmount"), 0) AS tax,
                     COALESCE(SUM(b."GrandTotal"), 0) AS gross
              FROM "Bills" b
              JOIN "Orders" o ON o."Id" = b."OrderId"
              WHERE b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
              GROUP BY 1),
            r AS (
              -- A refund belongs to the day it was paid back, not to the day of the sale (SHF-005, BD-08); reversals are not refunds of a sale.
              SELECT ((p."PaidAt" + make_interval(mins => {window.ShiftMinutes})) AT TIME ZONE 'UTC')::date AS k,
                     COALESCE(-SUM(p."Amount"), 0) AS refunds
              FROM "Payments" p
              WHERE p."RefundOfPaymentId" IS NOT NULL AND NOT p."IsReversal" AND p."Status" <> {VoidedPayment}
                AND p."PaidAt" >= {window.FromUtc} AND p."PaidAt" < {window.ToUtc}
              GROUP BY 1)
            SELECT COALESCE(s.k, r.k) AS "Day",
                   COALESCE(s.bills, 0) AS "Bills", COALESCE(s.covers, 0) AS "Covers",
                   COALESCE(s.subtotal, 0) AS "Subtotal", COALESCE(s.discounts, 0) AS "Discounts", COALESCE(s.tax, 0) AS "Tax",
                   COALESCE(s.gross, 0) AS "GrossSales", COALESCE(r.refunds, 0) AS "Refunds",
                   COALESCE(s.gross, 0) - COALESCE(r.refunds, 0) AS "NetSales"
            FROM s FULL OUTER JOIN r ON r.k = s.k
            ORDER BY 1
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<HourlySalesRowDto>> HourlySalesAsync(ReportWindow window, CancellationToken cancellationToken)
    {
        var rows = await _db.Database.SqlQuery<HourlySalesRowDto>($"""
            WITH s AS (
              SELECT to_char((b."SettledAt" + make_interval(mins => {window.ShiftMinutes})) AT TIME ZONE 'UTC', 'HH24:00') AS k,
                     COUNT(*)::int AS bills,
                     COALESCE(SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 0)::int AS covers,
                     COALESCE(SUM(b."Subtotal"), 0) AS subtotal,
                     COALESCE(SUM(b."DiscountAmount"), 0) AS discounts,
                     COALESCE(SUM(b."TaxAmount"), 0) AS tax,
                     COALESCE(SUM(b."GrandTotal"), 0) AS gross
              FROM "Bills" b
              JOIN "Orders" o ON o."Id" = b."OrderId"
              WHERE b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
              GROUP BY 1),
            r AS (
              SELECT to_char((p."PaidAt" + make_interval(mins => {window.ShiftMinutes})) AT TIME ZONE 'UTC', 'HH24:00') AS k,
                     COALESCE(-SUM(p."Amount"), 0) AS refunds
              FROM "Payments" p
              WHERE p."RefundOfPaymentId" IS NOT NULL AND NOT p."IsReversal" AND p."Status" <> {VoidedPayment}
                AND p."PaidAt" >= {window.FromUtc} AND p."PaidAt" < {window.ToUtc}
              GROUP BY 1)
            SELECT COALESCE(s.k, r.k) AS "Hour",
                   COALESCE(s.bills, 0) AS "Bills", COALESCE(s.covers, 0) AS "Covers",
                   COALESCE(s.subtotal, 0) AS "Subtotal", COALESCE(s.discounts, 0) AS "Discounts", COALESCE(s.tax, 0) AS "Tax",
                   COALESCE(s.gross, 0) AS "GrossSales", COALESCE(r.refunds, 0) AS "Refunds",
                   COALESCE(s.gross, 0) - COALESCE(r.refunds, 0) AS "NetSales"
            FROM s FULL OUTER JOIN r ON r.k = s.k
            ORDER BY 1
            """).ToListAsync(cancellationToken);

        var byHour = rows.ToDictionary(r => r.Hour);
        var result = new List<HourlySalesRowDto>(24);
        for (var h = 0; h < 24; h++)
        {
            var label = $"{h:00}:00";
            if (byHour.TryGetValue(label, out var existing))
            {
                result.Add(existing);
            }
            else
            {
                result.Add(new HourlySalesRowDto
                {
                    Hour = label,
                    Bills = 0,
                    Covers = 0,
                    Subtotal = 0m,
                    Discounts = 0m,
                    Tax = 0m,
                    GrossSales = 0m,
                    Refunds = 0m,
                    NetSales = 0m,
                });
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<MonthlySalesRowDto>> MonthlySalesAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<MonthlySalesRowDto>($"""
            WITH s AS (
              SELECT to_char((b."SettledAt" + make_interval(mins => {window.ShiftMinutes})) AT TIME ZONE 'UTC', 'YYYY-MM') AS k,
                     COUNT(*)::int AS bills,
                     COALESCE(SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 0)::int AS covers,
                     COALESCE(SUM(b."DiscountAmount"), 0) AS discounts,
                     COALESCE(SUM(b."TaxAmount"), 0) AS tax,
                     COALESCE(SUM(b."GrandTotal"), 0) AS gross
              FROM "Bills" b
              JOIN "Orders" o ON o."Id" = b."OrderId"
              WHERE b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
              GROUP BY 1),
            r AS (
              SELECT to_char((p."PaidAt" + make_interval(mins => {window.ShiftMinutes})) AT TIME ZONE 'UTC', 'YYYY-MM') AS k,
                     COALESCE(-SUM(p."Amount"), 0) AS refunds
              FROM "Payments" p
              WHERE p."RefundOfPaymentId" IS NOT NULL AND NOT p."IsReversal" AND p."Status" <> {VoidedPayment}
                AND p."PaidAt" >= {window.FromUtc} AND p."PaidAt" < {window.ToUtc}
              GROUP BY 1)
            SELECT COALESCE(s.k, r.k) AS "Month",
                   COALESCE(s.bills, 0) AS "Bills", COALESCE(s.covers, 0) AS "Covers",
                   COALESCE(s.discounts, 0) AS "Discounts", COALESCE(s.tax, 0) AS "Tax",
                   COALESCE(s.gross, 0) AS "GrossSales", COALESCE(r.refunds, 0) AS "Refunds",
                   COALESCE(s.gross, 0) - COALESCE(r.refunds, 0) AS "NetSales"
            FROM s FULL OUTER JOIN r ON r.k = s.k
            ORDER BY 1
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ItemSalesRowDto>> ItemSalesAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<ItemSalesRowDto>($"""
            SELECT bi."ItemName" AS "ItemName", COALESCE(bi."PortionName", '') AS "Portion", c."Name" AS "Category",
                   SUM(bi."Quantity")::int AS "Quantity", SUM(bi."LineSubtotal") AS "Amount", 0::numeric AS "SharePercent"
            FROM "BillItems" bi
            JOIN "Bills" b ON b."Id" = bi."BillId"
            JOIN "OrderItems" oi ON oi."Id" = bi."OrderItemId"
            JOIN "MenuItems" mi ON mi."Id" = oi."MenuItemId"
            JOIN "Categories" c ON c."Id" = mi."CategoryId"
            WHERE b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
              AND oi."IsShareLine" = FALSE
            GROUP BY bi."ItemName", COALESCE(bi."PortionName", ''), c."Name"
            ORDER BY "Amount" DESC, "ItemName", "Portion"
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CategorySalesRowDto>> CategorySalesAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<CategorySalesRowDto>($"""
            SELECT c."Name" AS "Category", COUNT(DISTINCT mi."Id")::int AS "Items",
                   SUM(bi."Quantity")::int AS "Quantity", SUM(bi."LineSubtotal") AS "Amount", 0::numeric AS "SharePercent"
            FROM "BillItems" bi
            JOIN "Bills" b ON b."Id" = bi."BillId"
            JOIN "OrderItems" oi ON oi."Id" = bi."OrderItemId"
            JOIN "MenuItems" mi ON mi."Id" = oi."MenuItemId"
            JOIN "Categories" c ON c."Id" = mi."CategoryId"
            WHERE b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
            GROUP BY c."Name"
            ORDER BY "Amount" DESC
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PaymentSummaryRowDto>> PaymentsAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<PaymentSummaryRowDto>($"""
            SELECT pm."Name" AS "Method",
                   COUNT(*) FILTER (WHERE p."RefundOfPaymentId" IS NULL)::int AS "Payments",
                   COALESCE(SUM(p."Amount") FILTER (WHERE p."RefundOfPaymentId" IS NULL), 0) AS "Amount",
                   COUNT(*) FILTER (WHERE p."RefundOfPaymentId" IS NOT NULL)::int AS "Refunds",
                   COALESCE(-SUM(p."Amount") FILTER (WHERE p."RefundOfPaymentId" IS NOT NULL), 0) AS "RefundAmount",
                   COALESCE(SUM(p."Amount"), 0) AS "Net"
            FROM "Payments" p
            JOIN "PaymentMethods" pm ON pm."Id" = p."PaymentMethodId"
              -- Refunded originals stay in: their negative refund rows would otherwise be subtracted from nothing (RPT-001).
            WHERE p."PaidAt" >= {window.FromUtc} AND p."PaidAt" < {window.ToUtc}
              AND p."Status" <> {(int)HotelPOS.Contracts.Enums.PaymentRecordStatus.Voided}
            GROUP BY pm."Name", pm."SortOrder"
            ORDER BY pm."SortOrder", pm."Name"
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CancelledOrderRowDto>> CancellationsAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<CancelledOrderRowDto>($"""
            SELECT o."OrderNumber" AS "OrderNumber", t."Code" AS "TableCode",
                   o."BillLetter" AS "Bill",
                   (SELECT STRING_AGG(c."Number"::text, ',' ORDER BY c."Number")
                    FROM "OrderChairs" oc JOIN "Chairs" c ON c."Id" = oc."ChairId"
                    WHERE oc."OrderId" = o."Id") AS "Chairs",
                   w."DisplayName" AS "WaiterName",
                   o."CancelledAt" AS "CancelledAtUtc", cb."DisplayName" AS "CancelledBy", o."CancelReason" AS "CancelReason",
                   (SELECT COALESCE(SUM(oi."Quantity"), 0) FROM "OrderItems" oi WHERE oi."OrderId" = o."Id")::int AS "Items",
                   (SELECT COALESCE(SUM(oi."UnitPrice" * oi."Quantity"), 0) FROM "OrderItems" oi WHERE oi."OrderId" = o."Id") AS "ApproxAmount"
            FROM "Orders" o
            JOIN "Tables" t ON t."Id" = o."TableId"
            JOIN "Users" w ON w."Id" = o."WaiterId"
            LEFT JOIN "Users" cb ON cb."Id" = o."CancelledBy"
            WHERE o."Status" = {OrderCancelled} AND o."CancelledAt" >= {window.FromUtc} AND o."CancelledAt" < {window.ToUtc}
            ORDER BY o."CancelledAt" DESC
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<DiscountRowDto>> DiscountsAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<DiscountRowDto>($"""
            SELECT b."InvoiceNumber" AS "InvoiceNumber", b."TableCode" AS "TableCode",
                   b."BillLetter" AS "Bill", b."ChairNumbersCsv" AS "Chairs",
                   COALESCE(d."Name", b."DiscountReason", 'Manual') AS "Discount",
                   CASE b."DiscountType" WHEN 1 THEN 'Percent' WHEN 2 THEN 'Fixed' ELSE '' END AS "Type",
                   COALESCE(b."DiscountValue", 0) AS "Value", b."Subtotal" AS "Subtotal", b."DiscountAmount" AS "Amount",
                   ap."DisplayName" AS "ApprovedBy", b."SettledAt" AS "SettledAtUtc"
            FROM "Bills" b
            LEFT JOIN "Discounts" d ON d."Id" = b."DiscountId"
            LEFT JOIN "Users" ap ON ap."Id" = b."DiscountApprovedBy"
            WHERE b."Status" = {BillSettled} AND b."DiscountAmount" > 0 AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
            ORDER BY b."SettledAt" DESC
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TaxCollectionRowDto>> TaxesAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<TaxCollectionRowDto>($"""
            SELECT bi."TaxRatePercent" AS "RatePercent", COUNT(DISTINCT b."Id")::int AS "Bills",
                   SUM(bi."LineSubtotal" - bi."DiscountShare") AS "TaxableAmount", SUM(bi."TaxAmount") AS "TaxAmount"
            FROM "BillItems" bi
            JOIN "Bills" b ON b."Id" = bi."BillId"
            WHERE b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
            GROUP BY bi."TaxRatePercent"
            ORDER BY bi."TaxRatePercent"
            """).ToListAsync(cancellationToken);

    // Phase 22 F4: ExpenseDate is a calendar date chosen by the user, so the window's business days are compared as
    // dates (inclusive), not as the UTC instants the bill queries use. Voided expenses never count.
    public async Task<IReadOnlyList<ExpenseCategoryTotal>> ExpensesByCategoryAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<ExpenseCategoryTotal>($"""
            SELECT c."Name" AS "Category", COALESCE(SUM(e."Amount"), 0) AS "Amount"
            FROM "Expenses" e
            JOIN "ExpenseCategories" c ON c."Id" = e."CategoryId"
            WHERE NOT e."IsVoid" AND e."ExpenseDate" >= {window.From} AND e."ExpenseDate" <= {window.To}
            GROUP BY c."Name", c."SortOrder"
            ORDER BY c."SortOrder", c."Name"
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WaiterPerformanceRowDto>> WaitersAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<WaiterPerformanceRowDto>($"""
            SELECT u."DisplayName" AS "WaiterName",
                   COUNT(b."Id")::int AS "Orders",
                   COALESCE(SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 0)::int AS "Covers",
                   COALESCE(SUM(b."GrandTotal" - b."RefundedAmount"), 0) AS "NetSales",
                   CASE WHEN COUNT(b."Id") = 0 THEN 0 ELSE ROUND(SUM(b."GrandTotal") / COUNT(b."Id"), 2) END AS "AverageOrderValue",
                   CASE WHEN COALESCE(SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 0) = 0
                        THEN 0
                        ELSE ROUND(COALESCE(SUM(b."GrandTotal" - b."RefundedAmount"), 0) / SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 2)
                   END AS "AverageSpendPerGuest",
                   (SELECT COUNT(*) FROM "Orders" c
                      WHERE c."WaiterId" = u."Id" AND c."Status" = {OrderCancelled} AND c."CancelledAt" >= {window.FromUtc} AND c."CancelledAt" < {window.ToUtc})::int AS "Cancellations"
            FROM "Users" u
            JOIN "Bills" b ON b."WaiterId" = u."Id" AND b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
            JOIN "Orders" o ON o."Id" = b."OrderId"
            GROUP BY u."Id", u."DisplayName"
            ORDER BY "NetSales" DESC
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<FloorPerformanceRowDto>> FloorPerformanceAsync(ReportWindow window, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<FloorPerformanceRowDto>($"""
            SELECT t."Code" AS "TableCode",
                   s."Name" AS "SectionName",
                   t."Capacity" AS "ChairCount",
                   COUNT(DISTINCT o."Id")::int AS "Orders",
                   COALESCE(SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 0)::int AS "Covers",
                   COALESCE(SUM(b."GrandTotal" - b."RefundedAmount"), 0) AS "NetSales",
                   CASE WHEN t."Capacity" <= 0 THEN 0 ELSE ROUND(COALESCE(SUM(b."GrandTotal" - b."RefundedAmount"), 0) / t."Capacity", 2) END AS "RevenuePerChair",
                   CASE WHEN COALESCE(SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 0) = 0
                        THEN 0
                        ELSE ROUND(COALESCE(SUM(b."GrandTotal" - b."RefundedAmount"), 0) / SUM(CASE WHEN b."SplitIndex" = 0 THEN o."GuestCount" ELSE 0 END), 2)
                   END AS "AverageSpendPerGuest",
                   ROUND(COALESCE(AVG(EXTRACT(EPOCH FROM (b."SettledAt" - o."CreatedAt")) / 60), 0)::numeric, 1) AS "AverageTurnoverMinutes",
                   ROUND(COALESCE(AVG(EXTRACT(EPOCH FROM (o."ServedAt" - o."SubmittedAt")) / 60)
                       FILTER (WHERE o."ServedAt" IS NOT NULL AND o."SubmittedAt" IS NOT NULL), 0)::numeric, 1) AS "AverageTimeToServeMinutes"
            FROM "Tables" t
            JOIN "Sections" s ON s."Id" = t."SectionId"
            LEFT JOIN "Orders" o ON o."TableId" = t."Id" AND o."Status" <> {OrderCancelled}
            LEFT JOIN "Bills" b ON b."OrderId" = o."Id" AND b."Status" = {BillSettled} AND b."SettledAt" >= {window.FromUtc} AND b."SettledAt" < {window.ToUtc}
            WHERE t."IsActive" = TRUE
            GROUP BY t."Id", t."Code", s."Name", t."Capacity", t."SortOrder"
            ORDER BY t."SortOrder", t."Code"
            """).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<KitchenPerformanceRowDto>> KitchenAsync(ReportWindow window, int lateMinutes, CancellationToken cancellationToken) =>
        await _db.Database.SqlQuery<KitchenPerformanceRowDto>($"""
            SELECT s."Code" AS "Station", COUNT(*)::int AS "Tickets",
                   ROUND(COALESCE(AVG(EXTRACT(EPOCH FROM (k."AcceptedAt" - k."CreatedAt")) / 60), 0)::numeric, 1) AS "AverageAcceptMinutes",
                   ROUND(COALESCE(AVG(EXTRACT(EPOCH FROM (k."ReadyAt" - k."StartedAt")) / 60), 0)::numeric, 1) AS "AveragePrepMinutes",
                   ROUND(COALESCE(AVG(EXTRACT(EPOCH FROM (k."ReadyAt" - k."CreatedAt")) / 60), 0)::numeric, 1) AS "AverageTotalMinutes",
                   COUNT(*) FILTER (WHERE k."ReadyAt" - k."CreatedAt" > make_interval(mins => {lateMinutes}))::int AS "LateTickets",
                   ROUND(100.0 * COUNT(*) FILTER (WHERE k."ReadyAt" - k."CreatedAt" > make_interval(mins => {lateMinutes})) / COUNT(*), 1) AS "LatePercent"
            FROM "KitchenOrders" k
            JOIN "PreparationStations" s ON s."Id" = k."PreparationStationId"
            WHERE k."Status" IN (4, 5) AND k."ReadyAt" IS NOT NULL AND k."CreatedAt" >= {window.FromUtc} AND k."CreatedAt" < {window.ToUtc}
            GROUP BY s."Id", s."Code", s."SortOrder"
            ORDER BY s."SortOrder", s."Code"
            """).ToListAsync(cancellationToken);
}
