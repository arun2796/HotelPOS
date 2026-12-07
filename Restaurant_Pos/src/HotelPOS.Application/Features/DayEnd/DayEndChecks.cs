using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Features.Reports;
using HotelPOS.Application.Features.Shifts;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Cash;
using HotelPOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.DayEnd;

// The pre-check (what still blocks the day) and the day's totals, read by the wizard and stored by the close.
internal sealed class DayEndChecks
{
    private const int MaxDetails = 20;

    private readonly IAppDbContext _db;
    private readonly IBusinessDays _businessDays;
    private readonly IClock _clock;
    private readonly IReportQueries _reports;
    private readonly ShiftSteps _shifts;

    public DayEndChecks(IAppDbContext db, IBusinessDays businessDays, IClock clock, IReportQueries reports, ShiftSteps shifts)
    {
        _db = db;
        _businessDays = businessDays;
        _clock = clock;
        _reports = reports;
        _shifts = shifts;
    }

    public async Task<DateOnly> DefaultDayAsync(CancellationToken cancellationToken)
    {
        var calendar = await _businessDays.GetAsync(cancellationToken);
        var today = calendar.DayOf(_clock.UtcNow);
        var previous = today.AddDays(-1);
        var previousOpen = !await _db.BusinessDayCloses.AnyAsync(c => c.BusinessDay == previous && c.Status == BusinessDayStatus.Closed, cancellationToken);
        var previousTradedAndOpen = previousOpen && await TradedAsync(calendar, previous, cancellationToken);
        return BusinessDay.DefaultForDayEnd(today, previousTradedAndOpen, await TradedAsync(calendar, today, cancellationToken));
    }

    public Task<BusinessDayStatus?> StatusAsync(DateOnly day, CancellationToken cancellationToken) =>
        _db.BusinessDayCloses.AsNoTracking().Where(c => c.BusinessDay == day).Select(c => (BusinessDayStatus?)c.Status).FirstOrDefaultAsync(cancellationToken);

    // Everything started before the day ended that is still unfinished. Each item needs an override with a reason.
    public async Task<IReadOnlyList<DayEndCheckItemDto>> BlockingAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var calendar = await _businessDays.GetAsync(cancellationToken);
        var (_, endUtc) = calendar.Range(day, day);

        var orders = await _db.Orders.AsNoTracking()
            .Where(o => o.CreatedAt < endUtc && o.Status != OrderStatus.Paid && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
            .OrderBy(o => o.OrderNumber)
            .Select(o => new { o.OrderNumber, Table = o.Table!.Code, o.Status })
            .ToListAsync(cancellationToken);
        var bills = await _db.Bills.AsNoTracking()
            .Where(b => b.CreatedAt < endUtc && (b.Status == BillStatus.Open || b.Status == BillStatus.Finalized))
            .OrderBy(b => b.BillNumber)
            .Select(b => new { b.BillNumber, b.TableCode, Due = b.GrandTotal - b.PaidAmount, b.Status })
            .ToListAsync(cancellationToken);
        var openShifts = await _db.CashShifts.AsNoTracking()
            .Where(s => s.Status == CashShiftStatus.Open && s.BusinessDay <= day)
            .OrderBy(s => s.OpenedAt)
            .ToListAsync(cancellationToken);
        var shifts = (await _shifts.ToDtosAsync(openShifts.Select(s => (s, (decimal?)null)).ToList(), cancellationToken))
            .Select(s => new { s.OpenedAtUtc, Device = s.DeviceName, Cashier = s.CashierName })
            .ToList();
        var tickets = await _db.KitchenOrders.AsNoTracking()
            .Where(t => t.CreatedAt < endUtc && t.Status != KitchenOrderStatus.Completed && t.Status != KitchenOrderStatus.Cancelled)
            .OrderBy(t => t.CreatedAt)
            .Select(t => new { t.TicketNumber, t.Status })
            .ToListAsync(cancellationToken);

        // Chairs are released only when the waiter marks the group Departed (owner rule), so a paid group nobody marked stays
        // "seated" into the next day. Unpaid groups are already listed under open orders.
        var seatedRows = await (from oc in _db.OrderChairs.AsNoTracking()
                                join o in _db.Orders.AsNoTracking() on oc.OrderId equals o.Id
                                where oc.IsActive && o.CreatedAt < endUtc
                                      && (o.Status == OrderStatus.Paid || o.Status == OrderStatus.Completed)
                                select new { o.OrderNumber, Table = oc.Chair!.Table!.Code, Chair = oc.Chair.Number })
            .ToListAsync(cancellationToken);
        var seated = seatedRows
            .GroupBy(r => r.OrderNumber)
            .OrderBy(g => g.Key)
            .Select(g => $"Order {g.Key} · {string.Join(", ", g.GroupBy(r => r.Table).OrderBy(t => t.Key).Select(t => $"{t.Key} chair {string.Join("+", t.Select(r => r.Chair).OrderBy(n => n))}"))} · paid, not marked departed")
            .ToList();

        return new[]
        {
            Item(DayEndCheckCodes.OpenOrders, "Open orders", orders.Select(o => $"Order {o.OrderNumber} · {o.Table} · {o.Status}").ToList()),
            Item(DayEndCheckCodes.UnpaidBills, "Unpaid bills", bills.Select(b => $"Bill {b.BillNumber} · {b.TableCode} · {b.Status} · {b.Due.ToString("0.00", CultureInfo.InvariantCulture)} due").ToList()),
            Item(DayEndCheckCodes.OpenShifts, "Open cash shifts", shifts.Select(s => $"{s.Device} · {s.Cashier} since {Local(s.OpenedAtUtc)}").ToList()),
            Item(DayEndCheckCodes.OpenKitchenTickets, "Kitchen tickets not completed", tickets.Select(t => $"Ticket {t.TicketNumber} · {t.Status}").ToList()),
            Item(DayEndCheckCodes.SeatedGuests, "Paid guests still seated", seated),
        }.Where(i => i.Count > 0).ToList();
    }

    public async Task<DayEndSummaryDto> SummaryAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var calendar = await _businessDays.GetAsync(cancellationToken);
        var window = ReportRanges.Window(calendar, day, day);
        var sales = (await _reports.DailySalesAsync(window, cancellationToken)).FirstOrDefault();
        var payments = await _reports.PaymentsAsync(window, cancellationToken);
        var collections = await NonTillAsync(day, cancellationToken);
        var shifts = await _db.CashShifts.AsNoTracking().Include(s => s.Counts).Include(s => s.Movements)
            .Where(s => s.BusinessDay == day)
            .OrderBy(s => s.OpenedAt).ThenBy(s => s.Id)
            .ToListAsync(cancellationToken);
        var shiftRows = new List<(CashShift, decimal?)>();
        foreach (var shift in shifts)
        {
            shiftRows.Add((shift, shift.IsOpen ? (await _shifts.BreakdownAsync(shift, cancellationToken)).Expected : shift.ExpectedCash));
        }

        var shiftDtos = await _shifts.ToDtosAsync(shiftRows, cancellationToken);
        // Phase 18: shortages and excesses of the day's shifts (SHF-007) and the sales-versus-collections bridge (RPT-002, RPT-008).
        var adjustments = await (from a in _db.CashAdjustments.AsNoTracking()
                                 join s in _db.CashShifts.AsNoTracking() on a.ShiftId equals s.Id
                                 join u in _db.Users.AsNoTracking() on s.CashierUserId equals u.Id
                                 where s.BusinessDay == day
                                 orderby a.At, a.Id
                                 select new DayEndAdjustmentRowDto { ShiftId = s.Id, CashierName = u.DisplayName, Amount = a.Amount, Reason = a.Reason, AtUtc = a.At })
            .ToListAsync(cancellationToken);
        var bridge = await _reports.DayEndReconciliationAsync(window, cancellationToken);
        var exceptions = await NoShiftExceptionsAsync(window, cancellationToken);
        return new DayEndSummaryDto
        {
            Bills = sales?.Bills ?? 0,
            GrossSales = sales?.GrossSales ?? 0m,
            Discounts = sales?.Discounts ?? 0m,
            Tax = sales?.Tax ?? 0m,
            Refunds = sales?.Refunds ?? 0m,
            NetSales = sales?.NetSales ?? 0m,
            Payments = payments.Select(p => new DayEndPaymentRowDto
            {
                Method = p.Method,
                Payments = p.Payments,
                Amount = p.Amount,
                RefundAmount = p.RefundAmount,
                Net = p.Net,
            }).ToList(),
            NonTillCollections = collections,
            NonTillTotal = collections.Sum(c => c.Amount),
            Shifts = shiftDtos.Select(s => new DayEndShiftRowDto
            {
                ShiftId = s.Id,
                DeviceName = s.DeviceName,
                CashierName = s.CashierName,
                Status = s.Status,
                FloatAmount = s.FloatAmount,
                ExpectedCash = s.ExpectedCash,
                CountedCash = s.CountedCash,
                Variance = s.Variance,
                VarianceReason = s.VarianceReason,
                CashNet = s.NetCash,
                UpiNet = s.NetUpi,
                CardNet = s.NetCard,
                OtherNet = s.NetOther,
                TotalNet = s.NetTotalCollections,
                UpiVariance = s.UpiVariance,
                CardVariance = s.CardVariance,
            }).ToList(),
            CashVariance = shifts.Sum(s => s.Variance ?? 0m),
            CashAdjustmentsTotal = adjustments.Sum(a => a.Amount),
            Adjustments = adjustments,
            Exceptions = exceptions,
            Reconciliation = new DayEndReconciliationDto
            {
                CollectedOnTodaysInvoices = bridge.CollectedOnTodaysInvoices,
                CollectedOnEarlierInvoices = bridge.CollectedOnEarlierInvoices,
                CollectedOnLaterInvoices = bridge.CollectedOnLaterInvoices,
                CollectedOnBillsWithoutInvoice = bridge.CollectedOnBillsWithoutInvoice,
                RefundsToday = bridge.RefundsToday,
                ReversalsToday = bridge.ReversalsToday,
                NetCollections = bridge.NetCollections,
                UnpaidOnTodaysInvoices = bridge.UnpaidOnTodaysInvoices,
                ShiftsNet = bridge.ShiftsNet,
                ShiftsNetOutsideWindow = bridge.ShiftsNetOutsideWindow,
                OtherDaysShiftsNetInWindow = bridge.OtherDaysShiftsNetInWindow,
                OutsideAnyShiftNet = bridge.OutsideAnyShiftNet,
            },
        };
    }

    // BD-30: payments, refunds and reversals with no shift id taken after the attribution cut-over. Older rows are not exceptions (they
    // never had a shift). The approving manager is read from the audit row of the same bill that names NoShiftApprovedBy.
    private async Task<IReadOnlyList<DayEndExceptionRowDto>> NoShiftExceptionsAsync(ReportWindow window, CancellationToken cancellationToken)
    {
        var cutover = await _shifts.AttributionCutoverAsync(cancellationToken);
        var rows = await (from p in _db.Payments.AsNoTracking()
                          join b in _db.Bills.AsNoTracking() on p.BillId equals b.Id
                          join m in _db.PaymentMethods.AsNoTracking() on p.PaymentMethodId equals m.Id
                          join u in _db.Users.AsNoTracking() on p.ReceivedBy equals u.Id
                          where p.CashShiftId == null && p.Status != PaymentRecordStatus.Voided
                              && p.PaidAt >= window.FromUtc && p.PaidAt < window.ToUtc && p.PaidAt >= cutover
                          orderby p.PaidAt, p.Id
                          select new { p.Id, p.BillId, b.BillNumber, b.InvoiceNumber, Method = m.Name, p.Amount, Cashier = u.DisplayName, p.PaidAt })
            .Take(200)
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return Array.Empty<DayEndExceptionRowDto>();
        }

        var billIds = rows.Select(r => r.BillId.ToString(CultureInfo.InvariantCulture)).Distinct().ToList();
        var audits = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Bill" && a.EntityId != null && billIds.Contains(a.EntityId) && a.NewValues != null
                && (a.Action == AuditActions.PaymentReceived || a.Action == AuditActions.PaymentRefunded || a.Action == AuditActions.PaymentReversed)
                && a.NewValues.Contains("NoShiftApprovedBy"))
            .Select(a => new { a.EntityId, a.NewValues, a.Timestamp })
            .ToListAsync(cancellationToken);
        var approvals = new List<(string BillId, DateTime At, int ApprovedBy)>();
        foreach (var audit in audits)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(property.Name, "NoShiftApprovedBy", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == System.Text.Json.JsonValueKind.Number)
                    {
                        approvals.Add((audit.EntityId!, audit.Timestamp, property.Value.GetInt32()));
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // An audit row that is not JSON is skipped; the exception row then shows no approver.
            }
        }

        var approverIds = approvals.Select(a => a.ApprovedBy).Distinct().ToList();
        var names = approverIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.Users.AsNoTracking().Where(u => approverIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        return rows.Select(r =>
        {
            var match = approvals.Where(a => a.BillId == r.BillId.ToString(CultureInfo.InvariantCulture))
                .OrderBy(a => Math.Abs((a.At - r.PaidAt).TotalSeconds))
                .Select(a => ((int, DateTime, int)?)(0, a.At, a.ApprovedBy))
                .FirstOrDefault();
            return new DayEndExceptionRowDto
            {
                PaymentId = r.Id,
                BillId = r.BillId,
                BillLabel = r.InvoiceNumber ?? $"Bill {r.BillNumber}",
                Method = r.Method,
                Amount = r.Amount,
                CashierName = r.Cashier,
                ApprovedByName = match is { } m && names.TryGetValue(m.Item3, out var name) ? name : null,
                AtUtc = r.PaidAt,
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<NonTillCollectionDto>> NonTillAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var rows = await _db.NonTillCollections.AsNoTracking()
            .Where(c => c.BusinessDay == day)
            .OrderBy(c => c.RecordedAt).ThenBy(c => c.Id)
            .Join(_db.Users, c => c.RecordedBy, u => u.Id, (c, u) => new { Collection = c, u.DisplayName })
            .ToListAsync(cancellationToken);
        return rows.Select(r => ToDto(r.Collection, r.DisplayName)).ToList();
    }

    public static NonTillCollectionDto ToDto(NonTillCollection collection, string recordedBy) => new()
    {
        Id = collection.Id,
        BusinessDay = collection.BusinessDay,
        Method = collection.Method,
        Amount = collection.Amount,
        Reference = collection.Reference,
        Note = collection.Note,
        RecordedByName = recordedBy,
        RecordedAtUtc = collection.RecordedAt,
    };

    private async Task<bool> TradedAsync(BusinessDayCalculator calendar, DateOnly day, CancellationToken cancellationToken)
    {
        var (fromUtc, toUtc) = calendar.Range(day, day);
        return await _db.Payments.AnyAsync(p => p.PaidAt >= fromUtc && p.PaidAt < toUtc, cancellationToken)
            || await _db.CashShifts.AnyAsync(s => s.BusinessDay == day, cancellationToken);
    }

    private static string Local(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.Local).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static DayEndCheckItemDto Item(string code, string title, IReadOnlyList<string> details) => new()
    {
        Code = code,
        Title = title,
        Count = details.Count,
        Details = details.Take(MaxDetails).ToList(),
    };
}
