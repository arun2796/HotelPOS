using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.DayEnd.Commands;
using HotelPOS.Application.Features.Reports.Queries;
using HotelPOS.Application.Features.Shifts.Commands;
using HotelPOS.Application.Features.Shifts.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;
using HotelPOS.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Cash;

// Phase 19: the money scenarios of the Phase 10 gate (refund in a later shift, refund after day-end, payment while a shift closes,
// cash adjustments in the day-end) and the Phase 18 rule that the reports add up to the raw Payments and Bills rows.
// One biryani bill of 2 is 525 (250 x 2 + 5 % GST).
public class MoneyScenarioTests : CashTestBase
{
    private static readonly DayEndOverrideDto[] OverrideEverything = DayEndCheckCodes.All
        .Select(c => new DayEndOverrideDto { Code = c, Reason = "Test override" }).ToArray();

    public MoneyScenarioTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private static DateOnly Today => new(2026, 10, 7);

    private async Task<DenominationCountDto> CoinAsync(decimal value, int quantity) =>
        new() { DenominationId = await DenominationIdAsync(value, DenominationKind.Coin), Quantity = quantity };

    // 1525 = 3 x 500 + 20 + 5.
    private async Task<DenominationCountDto[]> Count1525Async() =>
        new[] { await NotesAsync(500m, 3), await NotesAsync(20m, 1), await CoinAsync(5m, 1) };

    private async Task<CloseShiftRequest> CloseRequestAsync(DenominationCountDto[] counts) =>
        new() { Counts = counts, RowVersion = (await SendAsync(new GetCurrentShiftQuery())).Value!.RowVersion };

    [Fact]
    public async Task ARefundInALaterShift_PostsToTheLaterShift_AndTheClosedZReportStaysAsPrinted()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0]);
        var shiftA = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 525m), Guid.NewGuid()))).Value;
        var closed = await SendAsync(new CloseShiftCommand(shiftA.Id, await CloseRequestAsync(await Count1525Async())));
        closed.IsSuccess.Should().BeTrue(closed.Error?.Message);
        closed.Value.Variance.Should().Be(0m);

        var shiftB = await OpenShiftAsync(CounterB, v.CashierB, "cashierB", Roles.Cashier, await NotesAsync(500m, 1));
        AsManager(v, CounterB);
        var refund = await SendAsync(new RefundPaymentCommand(bill.Id, new RefundRequest
        {
            PaymentId = paid.Payments.Single().Id, Amount = 100m, Reason = "Cold food", RowVersion = paid.RowVersion,
        }, Guid.NewGuid()));
        refund.IsSuccess.Should().BeTrue(refund.Error?.Message);

        (await QueryAsync(db => db.Payments.Where(p => p.Amount < 0).Select(p => p.CashShiftId).SingleAsync()))
            .Should().Be(shiftB.Id, "a refund is money out of the drawer that pays it, not of the shift that took the sale");
        var zA = (await SendAsync(new GetShiftReportQuery(shiftA.Id))).Value;
        zA.FromSnapshot.Should().BeTrue();
        (zA.CashSales, zA.CashRefunds, zA.ExpectedCash).Should().Be((525m, 0m, 1525m), "the refund does not rewrite a closed shift (SHF-004)");
        var xB = (await SendAsync(new GetShiftReportQuery(shiftB.Id))).Value;
        (xB.CashSales, xB.CashRefunds, xB.ExpectedCash).Should().Be((0m, 100m, 400m));
    }

    [Fact]
    public async Task ARefundAfterDayEnd_PostsToTheRefundDay_AndTheClosedDaysSalesAreUntouched()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0]);
        var shiftA = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 525m), Guid.NewGuid()))).Value;
        (await SendAsync(new CloseShiftCommand(shiftA.Id, await CloseRequestAsync(await Count1525Async())))).IsSuccess.Should().BeTrue();
        AsManager(v);
        (await SendAsync(new CloseBusinessDayCommand(Today, OverrideEverything, "test.dump"))).IsSuccess.Should().BeTrue();

        Clock.Advance(TimeSpan.FromDays(1));
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 1));
        AsManager(v, CounterA);
        var refund = await SendAsync(new RefundPaymentCommand(bill.Id, new RefundRequest
        {
            PaymentId = paid.Payments.Single().Id, Amount = 100m, Reason = "Late complaint", RowVersion = paid.RowVersion,
        }, Guid.NewGuid()));
        refund.IsSuccess.Should().BeTrue(refund.Error?.Message);

        var rows = (await SendAsAdminAsync(new GetDailySalesReportQuery(new ReportQuery { From = Today, To = Today.AddDays(1) }))).Value;
        var first = rows.Single(r => r.Day == Today);
        (first.Bills, first.GrossSales, first.Refunds, first.NetSales).Should().Be((1, 525m, 0m, 525m), "the closed day keeps its figures");
        var second = rows.Single(r => r.Day == Today.AddDays(1));
        (second.GrossSales, second.Refunds, second.NetSales).Should().Be((0m, 100m, -100m), "the refund is a movement of the day it was paid out on");
    }

    // The payment is committed on its own transaction but not yet visible; the close of the same shift waits for it, so the
    // counted cash that includes it reconciles with no variance. Afterwards the shift is closed and takes nothing more.
    [Fact]
    public async Task APaymentInFlightWhileTheShiftCloses_IsInsideTheClosedShift_AndLaterOnesAreRefused()
    {
        var v = await VenueAsync();
        var inFlight = await BillAsync(v, v.Tables[0]);
        var later = await BillAsync(v, v.Tables[1]);
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        var close = await CloseRequestAsync(await Count1525Async());

        await using var paying = Fixture.Services.CreateAsyncScope();
        var db = paying.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var paid = await paying.ServiceProvider.GetRequiredService<ISender>().Send(new AddPaymentCommand(inFlight.Id, Cash(inFlight, 525m), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);

        var closing = SendAsync(new CloseShiftCommand(shift.Id, close));
        await Task.Delay(500);
        closing.IsCompleted.Should().BeFalse("the close waits for the payment in flight");
        await transaction.CommitAsync();
        var closed = await closing;

        closed.IsSuccess.Should().BeTrue(closed.Error?.Message);
        (closed.Value.CashSales, closed.Value.ExpectedCash, closed.Value.Variance).Should().Be((525m, 1525m, 0m));
        var after = await SendAsync(new AddPaymentCommand(later.Id, Cash(later, 525m), Guid.NewGuid()));
        after.Error!.Code.Should().Be(ErrorCodes.ShiftRequired, "the shift is closed; the payment is not silently dropped into it");
        (await QueryAsync(db2 => db2.Payments.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task ACashShortage_BecomesAnAdjustment_ThatTheShiftReportAndTheDayEndBothShow()
    {
        var v = await VenueAsync();
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);

        var closed = await SendAsync(new CloseShiftCommand(shift.Id, new CloseShiftRequest
        {
            Counts = new[] { await NotesAsync(500m, 1), await NotesAsync(200m, 2), await NotesAsync(50m, 1) },
            VarianceReason = "Short by fifty",
            RowVersion = shift.RowVersion,
        }));

        closed.IsSuccess.Should().BeTrue(closed.Error?.Message);
        closed.Value.Variance.Should().Be(-50m);
        closed.Value.Adjustments.Should().ContainSingle(a => a.Amount == -50m && a.Reason == "Short by fifty");
        (await QueryAsync(db => db.CashAdjustments.Where(a => a.ShiftId == shift.Id).Select(a => a.Amount).ToListAsync())).Should().Equal(-50m);

        AsManager(v);
        var day = await SendAsync(new CloseBusinessDayCommand(Today, OverrideEverything, "test.dump"));
        day.IsSuccess.Should().BeTrue(day.Error?.Message);
        day.Value.CashAdjustmentsTotal.Should().Be(-50m);
        day.Value.Adjustments.Should().ContainSingle(a => a.ShiftId == shift.Id && a.Amount == -50m);
        day.Value.CashVariance.Should().Be(-50m);
    }

    // RPT-002 / RPT-008: sales on the invoice day, collections on the payment day; every report must add up to the raw rows.
    [Fact]
    public async Task ReportsOfASeededDay_AddUpToTheRawPaymentsAndBillsRows()
    {
        var v = await VenueAsync(tableCount: 5);
        var cashBill = await BillAsync(v, v.Tables[0]);
        var upiBill = await BillAsync(v, v.Tables[1]);
        var cardBill = await BillAsync(v, v.Tables[2]);
        var partBill = await BillAsync(v, v.Tables[3]);
        var unpaid = await BillAsync(v, v.Tables[4], quantity: 1);
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);

        var cash = (await SendAsync(new AddPaymentCommand(cashBill.Id, Cash(cashBill, 525m), Guid.NewGuid()))).Value;
        (await SendAsync(new AddPaymentCommand(upiBill.Id, new AddPaymentRequest { PaymentMethodId = 3, Amount = 525m, Reference = "UPI-1", RowVersion = upiBill.RowVersion }, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        (await SendAsync(new AddPaymentCommand(cardBill.Id, Card(cardBill, 525m), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        (await SendAsync(new AddPaymentCommand(partBill.Id, Cash(partBill, 200m), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        (await SendAsync(new FinalizeBillCommand(unpaid.Id, new BillActionRequest { RowVersion = unpaid.RowVersion }))).IsSuccess.Should().BeTrue();
        AsManager(v, CounterA);
        (await SendAsync(new RefundPaymentCommand(cashBill.Id, new RefundRequest
        {
            PaymentId = cash.Payments.Single().Id, Amount = 100m, Reason = "Cold food", RowVersion = cash.RowVersion,
        }, Guid.NewGuid()))).IsSuccess.Should().BeTrue();

        var rawPaid = await QueryAsync(db => db.Payments.Where(p => p.Amount > 0).GroupBy(p => p.PaymentMethodId).Select(g => new { Method = g.Key, Total = g.Sum(p => p.Amount), Count = g.Count() }).ToListAsync());
        var rawRefunds = await QueryAsync(db => db.Payments.Where(p => p.Amount < 0).SumAsync(p => -p.Amount));
        var rawInvoiced = await QueryAsync(db => db.Bills.Where(b => b.InvoiceNumber != null).SumAsync(b => b.GrandTotal));

        var payments = (await SendAsAdminAsync(new GetPaymentsReportQuery(new ReportQuery { From = Today, To = Today }))).Value;
        payments.Sum(p => p.Amount).Should().Be(rawPaid.Sum(r => r.Total), "the payments report is the Payments table");
        payments.Sum(p => p.RefundAmount).Should().Be(rawRefunds);
        payments.Sum(p => p.Net).Should().Be(rawPaid.Sum(r => r.Total) - rawRefunds);
        payments.Single(p => p.Method == "Cash").Amount.Should().Be(725m, "525 + the 200 part payment");
        payments.Single(p => p.Method == "UPI").Amount.Should().Be(525m);

        var days = (await SendAsAdminAsync(new GetDailySalesReportQuery(new ReportQuery { From = Today, To = Today }))).Value;
        var day = days.Single();
        day.GrossSales.Should().Be(rawInvoiced, "sales are every invoiced bill of the day (the unpaid and the part-paid ones too)");
        day.Refunds.Should().Be(rawRefunds);
        day.NetSales.Should().Be(rawInvoiced - rawRefunds);
        day.Bills.Should().Be(5);

        var outstanding = (await SendAsAdminAsync(new GetOutstandingReportQuery(new ReportQuery { From = Today, To = Today }))).Value;
        outstanding.Sum(o => o.Balance).Should().Be(rawInvoiced - rawPaid.Sum(r => r.Total), "owed = the unpaid invoice 263 + the rest of the part-paid one 325; a refund does not reopen a settled bill");
        outstanding.Sum(o => o.Balance).Should().Be(588m);
    }

    [Fact]
    public async Task ARefundRetriedWithTheSameKey_IsTakenOnce_AndANewKeyIsANewRefund()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0]);
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 525m), Guid.NewGuid()))).Value;
        AsManager(v, CounterA);
        var request = new RefundRequest { PaymentId = paid.Payments.Single().Id, Amount = 100m, Reason = "Cold food", RowVersion = paid.RowVersion };
        var key = Guid.NewGuid();

        var first = await SendAsync(new RefundPaymentCommand(bill.Id, request, key));
        var retry = await SendAsync(new RefundPaymentCommand(bill.Id, request, key));

        first.IsSuccess.Should().BeTrue(first.Error?.Message);
        retry.IsSuccess.Should().BeTrue("a retry after a lost answer gets the stored answer");
        (await QueryAsync(db => db.Payments.CountAsync(p => p.Amount < 0))).Should().Be(1);
        (await QueryAsync(db => db.Bills.Where(b => b.Id == bill.Id).Select(b => b.RefundedAmount).SingleAsync())).Should().Be(100m, "not 200");

        var second = await SendAsync(new RefundPaymentCommand(bill.Id, request with { RowVersion = first.Value.RowVersion }, Guid.NewGuid()));
        second.IsSuccess.Should().BeTrue(second.Error?.Message);
        (await QueryAsync(db => db.Bills.Where(b => b.Id == bill.Id).Select(b => b.RefundedAmount).SingleAsync())).Should().Be(200m);
    }
}
