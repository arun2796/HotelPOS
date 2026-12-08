using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.DayEnd.Commands;
using HotelPOS.Application.Features.DayEnd.Queries;
using HotelPOS.Application.Features.Shifts.Commands;
using HotelPOS.Application.Features.Shifts.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Infrastructure.Persistence;
using HotelPOS.Infrastructure.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Cash;

// RunDayEnd takes a real pg_dump backup into a temporary folder; without the PostgreSQL client tools those scenarios
// return early, like the backup tests. The lock and refusal scenarios close the day through the close step directly.
public class DayEndTests : CashTestBase, IDisposable
{
    private static readonly DayEndOverrideDto[] OverrideEverything = DayEndCheckCodes.All
        .Select(c => new DayEndOverrideDto { Code = c, Reason = "Test override" }).ToArray();

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "hotelpos-dayend-tests-" + Guid.NewGuid().ToString("N"));

    public DayEndTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private static bool ToolsMissing => PostgresTools.Find("pg_dump", null) is null || PostgresTools.Find("pg_restore", null) is null;

    private static DateOnly Today => new(2026, 10, 7);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Precheck_ListsWhatIsStillOpen_AndRunRefusesWithoutOverrides()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0]);
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier);
        AsManager(v);

        var check = (await SendAsync(new GetDayEndPrecheckQuery(null))).Value;
        var run = await SendAsync(new RunDayEndCommand(new RunDayEndRequest()));

        check.BusinessDay.Should().Be(Today);
        check.Status.Should().BeNull();
        check.BlockingItems.Select(i => (i.Code, i.Count)).Should().BeEquivalentTo(new[]
        {
            (DayEndCheckCodes.OpenOrders, 1), (DayEndCheckCodes.UnpaidBills, 1), (DayEndCheckCodes.OpenShifts, 1), (DayEndCheckCodes.OpenKitchenTickets, 1),
        });
        check.BlockingItems.Single(i => i.Code == DayEndCheckCodes.UnpaidBills).Details.Single().Should().Contain($"Bill {bill.BillNumber}");
        check.BlockingItems.Single(i => i.Code == DayEndCheckCodes.OpenShifts).Details.Single().Should().Contain("BILLING-A");
        run.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        run.Error.Message.Should().Contain("override");
        (await QueryAsync(db => db.Backups.CountAsync())).Should().Be(0, "nothing runs while the day is blocked");
    }

    // Busy-day simulation 2026-12-07: a paid group nobody marked Departed kept its chairs through Day End, so the next morning the
    // floor showed them still seated. Day End now lists them; marking the group Departed clears the item.
    [Fact]
    public async Task Precheck_ListsPaidGuestsStillSeated_UntilTheGroupIsMarkedDeparted()
    {
        var v = await VenueAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var order = await SendAsync(new Features.Orders.Commands.CreateOrderCommand(new Contracts.Orders.CreateOrderRequest
        {
            TableId = v.Tables[1],
            GuestCount = 2,
            ChairNumbers = new[] { 1, 2 },
            Items = new[] { new Contracts.Orders.OrderItemInput { MenuItemId = v.Biryani, Quantity = 2 } },
            Submit = true,
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        await CompleteKitchenAsync(v, order.Value.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        foreach (var ticket in (await SendAsync(new Features.Orders.Queries.GetOrderQuery(order.Value.Id))).Value.Tickets)
        {
            (await SendAsync(new Features.Kitchen.Commands.CompleteKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        }

        var bill = await SendAsync(new RequestBillCommand(order.Value.Id));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        (await SendAsync(new AddPaymentCommand(bill.Value.Id, Cash(bill.Value, bill.Value.GrandTotal), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        AsManager(v);

        var seated = (await SendAsync(new GetDayEndPrecheckQuery(null))).Value.BlockingItems
            .Should().ContainSingle(i => i.Code == DayEndCheckCodes.SeatedGuests).Subject;
        seated.Count.Should().Be(1);
        seated.Details.Single().Should().Contain($"Order {order.Value.OrderNumber}").And.Contain("chair 1+2");

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new Features.Orders.Commands.MarkGroupDepartedCommand(order.Value.Id))).IsSuccess.Should().BeTrue();
        AsManager(v);
        (await SendAsync(new GetDayEndPrecheckQuery(null))).Value.BlockingItems
            .Should().NotContain(i => i.Code == DayEndCheckCodes.SeatedGuests);
    }

    [Fact]
    public async Task Run_TakesAVerifiedBackupFirst_ThenLocksTheDay_AndWritesThePack()
    {
        if (ToolsMissing)
        {
            return;
        }

        var v = await VenueAsync();
        await SetSettingAsync(SettingKeys.BackupPath, _folder);
        await SettledDayAsync(v);
        await SendAsync(new AddNonTillCollectionCommand(Today, new AddNonTillCollectionRequest { Method = "Owner UPI", Amount = 1200m, Reference = "UPI-1" }));
        Realtime.Reset();

        var result = await SendAsync(new RunDayEndCommand(new RunDayEndRequest { BusinessDay = Today }));

        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        result.Value.BusinessDay.Should().Be(Today);
        File.Exists(Path.Combine(_folder, result.Value.BackupFile)).Should().BeTrue();
        (await QueryAsync(db => db.Backups.SingleAsync())).Trigger.Should().Be(BackupTrigger.DayEnd);
        result.Value.Warnings.Should().BeEmpty();
        result.Value.PackFiles.Should().Contain($"daily-sales-{Today:yyyy-MM-dd}.csv").And.Contain($"shifts-{Today:yyyy-MM-dd}.csv");
        Directory.GetFiles(result.Value.PackFolder!).Should().HaveCount(result.Value.PackFiles.Count);
        var xlsxName = $"day-end-{Today:yyyy-MM-dd}.xlsx";
        var pdfName = $"day-end-{Today:yyyy-MM-dd}.pdf";
        result.Value.PackFiles.Should().Contain(xlsxName).And.Contain(pdfName);
        using (var workbook = new ClosedXML.Excel.XLWorkbook(Path.Combine(result.Value.PackFolder!, xlsxName)))
        {
            workbook.Worksheets.Select(w => w.Name).Should().Equal("Daily sales", "Payments", "Item sales", "Category sales", "Taxes", "Discounts", "Cancellations", "Waiters", "Kitchen", "Shifts", "Non-till collections", "Cash shortages and excesses", "Outstanding bills and invoices"); // Phase 18: adjustments and outstanding sheets
            var shiftHeaders = HotelPOS.Contracts.Reports.ReportSchema.Describe<DayEndShiftRowDto>().Select(c => c.Header).ToList();
            var shifts = workbook.Worksheet("Shifts");
            shifts.RowsUsed().First(r => r.Cell(1).GetString() == shiftHeaders[0]).CellsUsed().Select(c => c.GetString()).Should().Equal(shiftHeaders);
        }

        using (var pdf = UglyToad.PdfPig.PdfDocument.Open(Path.Combine(result.Value.PackFolder!, pdfName)))
        {
            pdf.NumberOfPages.Should().BeGreaterOrEqualTo(11);
            string.Join(" ", pdf.GetPages().SelectMany(p => p.GetWords()).Select(w => w.Text)).Should().Contain("Hotel").And.Contain("Non-till");
        }

        result.Value.Summary.Bills.Should().Be(1);
        result.Value.Summary.NonTillTotal.Should().Be(1200m);
        result.Value.Summary.Shifts.Should().ContainSingle(s => s.Status == CashShiftStatus.Closed && s.Variance == 0m);
        Realtime.Events.Should().ContainSingle(e => e.EventName == HubEvents.BusinessDayClosed).Which.Audience.Everyone.Should().BeTrue();

        var history = (await SendAsync(new GetDayEndHistoryQuery())).Value.Single();
        history.Status.Should().Be(BusinessDayStatus.Closed);
        history.BackupFile.Should().Be(result.Value.BackupFile);
        history.PackFolder.Should().Be(result.Value.PackFolder);
        history.Summary.NetSales.Should().Be(result.Value.Summary.NetSales);
        (await AuditCountAsync(AuditActions.DayEndClosed)).Should().Be(1);
        (await AuditCountAsync(AuditActions.DayEndPackWritten)).Should().Be(1);
    }

    [Fact]
    public async Task Run_WhenTheBackupFails_LeavesTheDayOpen()
    {
        var v = await VenueAsync();
        Directory.CreateDirectory(_folder);
        var notAFolder = Path.Combine(_folder, "file.txt");
        await File.WriteAllTextAsync(notAFolder, "a file where the backup folder should be");
        await SetSettingAsync(SettingKeys.BackupPath, notAFolder);
        await SettledDayAsync(v);

        var result = await SendAsync(new RunDayEndCommand(new RunDayEndRequest { BusinessDay = Today }));

        result.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        result.Error.Message.Should().Contain("still open");
        (await QueryAsync(db => db.BusinessDayCloses.CountAsync())).Should().Be(0);
        (await QueryAsync(db => db.Backups.SingleAsync())).Status.Should().Be(BackupStatus.Failed);
        var bill = await BillAsync(v, v.Tables[1]);
        await OpenShiftAsync(CounterB, v.CashierB, "cashierB", Roles.Cashier);
        AsCashierB(v);
        (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, bill.GrandTotal), Guid.NewGuid()))).IsSuccess.Should().BeTrue("the day is still open");
    }

    [Fact]
    public async Task AClosedDay_RefusesBillsPaymentsRefundsAndShifts_UntilAManagerReopensIt()
    {
        var v = await VenueAsync(tableCount: 3);
        var paid = await SettledDayAsync(v);
        var pending = await BillAsync(v, v.Tables[1]);
        AsManager(v);
        (await CloseDayAsync()).IsSuccess.Should().BeTrue();

        AsCashierB(v);
        var payment = await SendAsync(new AddPaymentCommand(pending.Id, Card(pending, pending.GrandTotal), Guid.NewGuid()));
        var shift = await SendAsync(new OpenShiftCommand(new OpenShiftRequest()));
        AsManager(v, CounterA);
        var refund = await SendAsync(new RefundPaymentCommand(paid.Id, new RefundRequest
        {
            PaymentId = paid.Payments.Single().Id, Amount = 10m, Reason = "Late complaint", RowVersion = paid.RowVersion,
        }, Guid.NewGuid()));
        var voided = await SendAsync(new VoidBillCommand(pending.Id, new VoidBillRequest { Reason = "Walked out", RowVersion = pending.RowVersion }));
        var newBill = await RequestBillForNewOrderAsync(v, v.Tables[2]);
        var collection = await SendAsync(new AddNonTillCollectionCommand(Today, new AddNonTillCollectionRequest { Method = "Cheque", Amount = 100m }));

        payment.Error!.Code.Should().Be(ErrorCodes.DayClosed);
        shift.Error!.Code.Should().Be(ErrorCodes.DayClosed);
        refund.Error!.Code.Should().Be(ErrorCodes.DayClosed);
        voided.Error!.Code.Should().Be(ErrorCodes.DayClosed);
        newBill.Error!.Code.Should().Be(ErrorCodes.DayClosed);
        collection.Error!.Code.Should().Be(ErrorCodes.DayClosed);

        var noReason = await SendAsync(new ReopenDayCommand(Today, new ReopenDayRequest { Reason = " " }));
        noReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        AsCashierB(v);
        (await SendAsync(new ReopenDayCommand(Today, new ReopenDayRequest { Reason = "Late bill" }))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
        AsManager(v);
        Realtime.Reset();
        var reopened = await SendAsync(new ReopenDayCommand(Today, new ReopenDayRequest { Reason = "Late bill for T02" }));
        reopened.IsSuccess.Should().BeTrue(reopened.Error?.Message);
        reopened.Value.Status.Should().Be(BusinessDayStatus.Reopened);
        reopened.Value.ReopenReason.Should().Be("Late bill for T02");
        Realtime.Events.Should().ContainSingle(e => e.EventName == HubEvents.BusinessDayReopened);
        (await AuditCountAsync(AuditActions.DayEndReopened)).Should().Be(1);

        AsCashierB(v);
        await OpenShiftAsync(CounterB, v.CashierB, "cashierB", Roles.Cashier); // Phase 10: a payment needs the cashier's shift (the day is open again)
        var late = await SendAsync(new AddPaymentCommand(pending.Id, Card(pending, pending.GrandTotal), Guid.NewGuid()));
        late.IsSuccess.Should().BeTrue(late.Error?.Message);
        AsManager(v);
        var again = await CloseDayAsync();
        again.IsSuccess.Should().BeTrue(again.Error?.Message);
        again.Value.Bills.Should().Be(2, "the rerun includes the late bill");
        (await QueryAsync(db => db.BusinessDayCloses.SingleAsync())).Status.Should().Be(BusinessDayStatus.Closed);
    }

    [Fact]
    public async Task RefundingABillOfAClosedDay_IsAllowedTheNextDay_AndPostsToTheRefundDay_AndNewBillsAreFine()
    {
        var v = await VenueAsync();
        var paid = await SettledDayAsync(v);
        AsManager(v);
        (await CloseDayAsync()).IsSuccess.Should().BeTrue();

        Clock.Advance(TimeSpan.FromDays(1));
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier);
        AsManager(v, CounterA);
        var refund = await SendAsync(new RefundPaymentCommand(paid.Id, new RefundRequest
        {
            PaymentId = paid.Payments.Single().Id, Amount = 10m, Reason = "Late complaint", RowVersion = paid.RowVersion,
        }, Guid.NewGuid()));
        var bill = await BillAsync(v, v.Tables[1]);
        AsCashierA(v);
        var pay = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, bill.GrandTotal), Guid.NewGuid()));

        // Phase 10 (BD-08, SHF-005): a refund takes the day it is paid out on, so the closed day stays untouched and the refund is allowed.
        refund.IsSuccess.Should().BeTrue(refund.Error?.Message);
        (await QueryAsync(db => db.Payments.Where(p => p.Amount < 0).Select(p => p.PaidAt).SingleAsync())).Should().Be(Clock.UtcNow);
        pay.IsSuccess.Should().BeTrue(pay.Error?.Message);
        AsManager(v);
        (await SendAsync(new GetDayEndPrecheckQuery(null))).Value.BusinessDay.Should().Be(Today.AddDays(1));
    }

    [Fact]
    public async Task JustAfterTheStartTime_TheUnclosedPreviousDayIsTheDefault()
    {
        var v = await VenueAsync();
        await SettledDayAsync(v);
        Clock.Advance(TimeSpan.FromDays(1));
        AsManager(v);

        var check = (await SendAsync(new GetDayEndPrecheckQuery(null))).Value;

        check.DefaultDay.Should().Be(Today, "yesterday traded and is not closed, and today has not traded yet");
        check.BusinessDay.Should().Be(Today);
    }

    [Fact]
    public async Task DayEndRacingAPayment_ClosesAfterIt()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0]);
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier);
        AsCashierA(v);

        await using var paying = Fixture.Services.CreateAsyncScope();
        var db = paying.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var paid = await paying.ServiceProvider.GetRequiredService<ISender>().Send(new AddPaymentCommand(bill.Id, Cash(bill, bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);

        var closing = CloseDayAsync();
        await Task.Delay(500);
        closing.IsCompleted.Should().BeFalse("Day End waits for the payment in flight");
        await transaction.CommitAsync();
        var closed = await closing;

        closed.IsSuccess.Should().BeTrue(closed.Error?.Message);
        closed.Value.Bills.Should().Be(1, "the payment that was in flight is in the day's totals");
        closed.Value.Payments.Should().ContainSingle(p => p.Method == "Cash" && p.Net == bill.GrandTotal);
    }

    [Fact]
    public async Task APaymentRacingDayEnd_WaitsAndIsRefused()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0]);
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier);
        AsManager(v);

        await using var closingScope = Fixture.Services.CreateAsyncScope();
        var db = closingScope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var closed = await closingScope.ServiceProvider.GetRequiredService<ISender>().Send(new CloseBusinessDayCommand(Today, OverrideEverything, "race.dump"));
        closed.IsSuccess.Should().BeTrue(closed.Error?.Message);

        AsCashierA(v);
        var paying = SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, bill.GrandTotal), Guid.NewGuid()));
        await Task.Delay(500);
        paying.IsCompleted.Should().BeFalse("the payment waits for Day End's lock");
        await transaction.CommitAsync();
        var paid = await paying;

        paid.Error!.Code.Should().Be(ErrorCodes.DayClosed);
        (await QueryAsync(d => d.Payments.CountAsync())).Should().Be(0);
    }

    // One settled cash bill on counter A whose shift is closed without variance; everything else is finished.
    private async Task<BillDetailDto> SettledDayAsync(Venue v)
    {
        var bill = await BillAsync(v, v.Tables[0]);
        await CompleteKitchenAsync(v, bill.OrderId);
        // FPG-KITCHEN (BD-04b): payment no longer closes Ready tickets, so the waiter picks the food up; Day End refuses to close over
        // kitchen tickets that are not completed.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        foreach (var ticket in (await SendAsync(new HotelPOS.Application.Features.Orders.Queries.GetOrderQuery(bill.OrderId))).Value.Tickets)
        {
            (await SendAsync(new HotelPOS.Application.Features.Kitchen.Commands.CompleteKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        }

        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 525m), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        // The guests leave and the waiter frees their chairs (chairs are released only on Departed).
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new HotelPOS.Application.Features.Orders.Commands.MarkGroupDepartedCommand(bill.OrderId))).IsSuccess.Should().BeTrue();
        AsCashierA(v);
        var current = (await SendAsync(new GetCurrentShiftQuery())).Value!;
        var closed = await SendAsync(new CloseShiftCommand(shift.Id, new CloseShiftRequest
        {
            Counts = new[] { await NotesAsync(500m, 3), await NotesAsync(20m, 1), new DenominationCountDto { DenominationId = await DenominationIdAsync(5m, DenominationKind.Coin), Quantity = 1 } },
            RowVersion = current.RowVersion,
        }));
        closed.IsSuccess.Should().BeTrue(closed.Error?.Message);
        AsManager(v);
        return paid.Value;
    }

    private Task<Common.Results.Result<DayEndSummaryDto>> CloseDayAsync() =>
        SendAsync(new CloseBusinessDayCommand(Today, OverrideEverything, "test.dump"));

    private async Task<Common.Results.Result<BillDetailDto>> RequestBillForNewOrderAsync(Venue v, int tableId)
    {
        var (user, name, roles, device) = (CurrentUser.UserId, CurrentUser.UserName, CurrentUser.Roles, CurrentUser.DeviceId);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var order = await SendAsync(new Features.Orders.Commands.CreateOrderCommand(new Contracts.Orders.CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = 1,
            Items = new[] { new Contracts.Orders.OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            Submit = true,
        }));
        var bill = await SendAsync(new RequestBillCommand(order.Value.Id));
        CurrentUser.SignIn(user!.Value, name!, roles.ToArray());
        CurrentUser.DeviceId = device;
        return bill;
    }
}
