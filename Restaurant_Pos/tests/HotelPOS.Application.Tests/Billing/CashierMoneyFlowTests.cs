using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Reports.Queries;
using HotelPOS.Application.Features.Shifts.Commands;
using HotelPOS.Application.Features.Shifts.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Billing;

// Final gap closure (billing agent): the money of the cashier flows, proved end to end on real PostgreSQL. Direct cashier
// ordering, a held order, dine-in with an additional order, mixed and part payments with change, the shift every payment and
// refund belongs to, what the physical drawer should hold, and the receipt-print state that must never change money.
// Only the money side is asserted; what the kitchen does on payment is not this class's business.
// One biryani is 263 (250 + 5 % GST, rounded); two are 525.
public class CashierMoneyFlowTests : CashTestBase
{
    public CashierMoneyFlowTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    protected override bool OpensCounterShifts => true;

    private Task<int> MethodIdAsync(string code) =>
        QueryAsync(db => db.PaymentMethods.Where(m => m.Code == code).Select(m => m.Id).SingleAsync());

    private async Task<AddPaymentRequest> UpiAsync(BillDetailDto bill, decimal amount) =>
        new() { PaymentMethodId = await MethodIdAsync(PaymentMethodCodes.Upi), Amount = amount, Reference = "UPI-REF-1001", RowVersion = bill.RowVersion };

    private static OrderItemInput Biryani(Venue v, int quantity) => new() { MenuItemId = v.Biryani, Quantity = quantity };

    private async Task<(int OrderId, BillDetailDto Bill)> CashierTakeawayBillAsync(Venue v, int quantity)
    {
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway, GuestCount = 1, CustomerName = "Walk-in", Items = new[] { Biryani(v, quantity) }, Submit = true,
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        var bill = await SendAsync(new RequestBillCommand(order.Value.Id));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        return (order.Value.Id, bill.Value);
    }

    // BD-06/07 and the drawer: a cashier takes a takeaway at the counter, the guest pays 200 in cash from a 500 note and the rest by UPI.
    [Fact]
    public async Task ADirectCashierTakeaway_PartCashWithChange_ThenUpi_BelongsToTheCashiersShift_AndOnlyTheCashEntersTheDrawer()
    {
        var v = await VenueAsync();
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        var (_, bill) = await CashierTakeawayBillAsync(v, 2);
        bill.GrandTotal.Should().Be(525m);

        var part = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 200m, tendered: 500m), Guid.NewGuid()));
        part.IsSuccess.Should().BeTrue(part.Error?.Message);
        (part.Value.Status, part.Value.PaidAmount, part.Value.BalanceDue).Should().Be((BillStatus.Finalized, 200m, 325m));
        part.Value.Payments.Single().ChangeAmount.Should().Be(300m, "the guest handed over 500 for 200");

        var rest = await SendAsync(new AddPaymentCommand(bill.Id, await UpiAsync(part.Value, 325m), Guid.NewGuid()));
        rest.IsSuccess.Should().BeTrue(rest.Error?.Message);
        (rest.Value.Status, rest.Value.BalanceDue).Should().Be((BillStatus.Settled, 0m));

        (await QueryAsync(db => db.Payments.Select(p => p.CashShiftId).ToListAsync())).Should().OnlyContain(id => id == shift.Id, "every payment names the shift that took it");
        var x = (await SendAsync(new GetShiftReportQuery(shift.Id))).Value;
        x.CashSales.Should().Be(200m, "change is handed back, so only the applied 200 is in the drawer");
        x.ExpectedCash.Should().Be(1000m + 200m, "the UPI 325 never enters the drawer");
        x.Shift.UpiCollections.Should().Be(325m);
        x.TotalCollections.Should().Be(525m);
    }

    [Fact]
    public async Task AHeldOrder_CannotBeBilled_UntilItIsSent_ThenIsPaidByCard_AndCardNeverEntersTheDrawer()
    {
        var v = await VenueAsync();
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 1));
        AsCashierA(v);
        var held = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway, GuestCount = 1, Items = new[] { Biryani(v, 1) }, Submit = false,
        }));
        held.IsSuccess.Should().BeTrue(held.Error?.Message);
        held.Value.Status.Should().Be(OrderStatus.Draft);

        var early = await SendAsync(new RequestBillCommand(held.Value.Id));
        early.IsFailure.Should().BeTrue("a held draft is not a sale yet");
        (await QueryAsync(db => db.Bills.CountAsync())).Should().Be(0);

        (await SendAsync(new SubmitOrderCommand(held.Value.Id))).IsSuccess.Should().BeTrue();
        var bill = (await SendAsync(new RequestBillCommand(held.Value.Id))).Value;
        bill.GrandTotal.Should().Be(263m);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, 263m), Guid.NewGuid()));

        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        paid.Value.Status.Should().Be(BillStatus.Settled);
        var x = (await SendAsync(new GetShiftReportQuery(shift.Id))).Value;
        (x.CashSales, x.ExpectedCash).Should().Be((0m, 500m));
        x.Shift.CardCollections.Should().Be(263m);
        (await QueryAsync(db => db.Payments.Select(p => p.CashShiftId).SingleAsync())).Should().Be(shift.Id);
    }

    // Dine-in: the bill is requested, the guests want one more, so the bill is withdrawn, the item added and the bill requested again;
    // the paid amount covers both. A later extra order on the paid table is its own order and its own bill.
    [Fact]
    public async Task ADineInOrder_WithAnAdditionalOrder_IsBilledOncePerRequest_AndEveryRupeeIsPaidAndAttributed()
    {
        var v = await VenueAsync();
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 1));
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        bill.GrandTotal.Should().Be(263m);
        var orderId = await QueryAsync(db => db.Bills.Where(b => b.Id == bill.Id).Select(b => b.OrderId).SingleAsync());

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var refused = await SendAsync(new AppendOrderItemsCommand(orderId, new AppendOrderItemsRequest { Items = new[] { Biryani(v, 1) } }));
        refused.Error!.Code.Should().Be(ErrorCodes.WithdrawBillFirst, "an item cannot slip onto a bill that is already requested");

        (await SendAsync(new WithdrawBillRequestCommand(orderId, "Guests want one more", bill.RowVersion))).IsSuccess.Should().BeTrue();
        (await SendAsync(new AppendOrderItemsCommand(orderId, new AppendOrderItemsRequest { Items = new[] { Biryani(v, 1) } }))).IsSuccess.Should().BeTrue();
        var again = (await SendAsync(new RequestBillCommand(orderId))).Value;
        again.GrandTotal.Should().Be(525m, "two biryani in all, billed once");

        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(again.Id, Cash(again, 525m, tendered: 600m), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        paid.Value.Status.Should().Be(BillStatus.Settled);
        paid.Value.Payments.Single().ChangeAmount.Should().Be(75m);

        // After payment: an additional order is a supplemental order with its own bill.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var extra = await SendAsync(new CreateSupplementalOrderCommand(orderId, new AppendOrderItemsRequest { Items = new[] { Biryani(v, 1) } }));
        extra.IsSuccess.Should().BeTrue(extra.Error?.Message);
        var extraBill = (await SendAsync(new RequestBillCommand(extra.Value.Id))).Value;
        extraBill.Id.Should().NotBe(again.Id);
        AsCashierA(v);
        (await SendAsync(new AddPaymentCommand(extraBill.Id, await UpiAsync(extraBill, 263m), Guid.NewGuid()))).IsSuccess.Should().BeTrue();

        var x = (await SendAsync(new GetShiftReportQuery(shift.Id))).Value;
        x.CashSales.Should().Be(525m);
        x.Shift.UpiCollections.Should().Be(263m);
        x.TotalCollections.Should().Be(525m + 263m);
        x.ExpectedCash.Should().Be(500m + 525m, "the float is one 500 note; the cash is only the dine-in 525");
    }

    // The bill is claimed by the cashier who took the first part; the second counter can take the rest after it is released, and each
    // part is in the shift of whoever took it.
    [Fact]
    public async Task AMixedBill_PaidInPartsAtTwoCounters_PutsEachPartInTheShiftOfTheCashierWhoTookIt()
    {
        var v = await VenueAsync();
        var shiftA = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 1));
        var shiftB = await OpenShiftAsync(CounterB, v.CashierB, "cashierB", Roles.Cashier, await NotesAsync(500m, 1));
        var bill = await BillAsync(v, v.Tables[0]);
        AsCashierA(v);
        var first = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 300m), Guid.NewGuid()))).Value;
        AsCashierB(v);
        var blocked = await SendAsync(new AddPaymentCommand(bill.Id, Card(first, 225m), Guid.NewGuid()));
        blocked.Error!.Code.Should().Be(ErrorCodes.BillClaimed, "the first cashier still holds the bill");
        AsCashierA(v);
        var released = await SendAsync(new ReleaseBillCommand(bill.Id));
        released.IsSuccess.Should().BeTrue(released.Error?.Message);

        AsCashierB(v);
        var settled = await SendAsync(new AddPaymentCommand(bill.Id, Card(released.Value, 225m), Guid.NewGuid()));
        settled.IsSuccess.Should().BeTrue(settled.Error?.Message);
        settled.Value.Status.Should().Be(BillStatus.Settled);

        var byShift = await QueryAsync(db => db.Payments.ToListAsync());
        byShift.Single(p => p.Amount == 300m).CashShiftId.Should().Be(shiftA.Id);
        byShift.Single(p => p.Amount == 225m).CashShiftId.Should().Be(shiftB.Id);
        AsCashierA(v);
        (await SendAsync(new GetShiftReportQuery(shiftA.Id))).Value.ExpectedCash.Should().Be(500m + 300m);
        AsCashierB(v);
        var b = (await SendAsync(new GetShiftReportQuery(shiftB.Id))).Value;
        (b.ExpectedCash, b.CashSales).Should().Be((500m, 0m), "the card part is not in cashier B's drawer");
        b.Shift.CardCollections.Should().Be(225m);
    }

    // Safety (owner decision flagged, notes): a cash Amount above the balance is only accepted with the cash the guest handed over,
    // so the change is a stated figure and not a guess; Amount 99999 with no Tendered used to be taken as "tendered 99999, change 99474".
    [Fact]
    public async Task CashAboveTheBalance_NeedsTheTenderedCash_SoTheChangeIsAStatedFigure()
    {
        var v = await VenueAsync();
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier);
        var bill = await BillAsync(v, v.Tables[0]);
        AsCashierA(v);

        var silent = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 99999m), Guid.NewGuid()));
        silent.IsFailure.Should().BeTrue("cash above the balance with no tendered figure is refused");
        silent.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        (await QueryAsync(db => db.Payments.CountAsync())).Should().Be(0);

        var stated = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 600m, tendered: 600m), Guid.NewGuid()));
        stated.IsSuccess.Should().BeTrue(stated.Error?.Message);
        var payment = stated.Value.Payments.Single();
        (payment.Amount, payment.TenderedAmount, payment.ChangeAmount).Should().Be((525m, 600m, 75m), "applied is the balance, change is what is handed back");
    }

    [Fact]
    public async Task CashEqualToOrBelowTheBalance_NeedsNoTenderedFigure()
    {
        var v = await VenueAsync();
        await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier);
        var bill = await BillAsync(v, v.Tables[0]);
        AsCashierA(v);

        var part = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 100m), Guid.NewGuid()));
        var exact = await SendAsync(new AddPaymentCommand(bill.Id, Cash(part.Value, 425m), Guid.NewGuid()));

        exact.IsSuccess.Should().BeTrue(exact.Error?.Message);
        exact.Value.Status.Should().Be(BillStatus.Settled);
        exact.Value.Payments.Select(p => p.ChangeAmount).Should().OnlyContain(c => c == 0m);
    }

    // BD-08: a card refund of a sale of a closed shift belongs to the refund day and the shift that is open now; it is money back to the
    // card, so it never changes what the drawer should hold, and the payments report of the refund day shows it.
    [Fact]
    public async Task ACardRefund_AfterTheShiftClosed_IsInTheCurrentShift_NeverTouchesTheDrawer_AndTheReportOfTheRefundDayShowsIt()
    {
        var v = await VenueAsync();
        var shiftA = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 1));
        var bill = await BillAsync(v, v.Tables[0]);
        AsCashierA(v);
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, 525m), Guid.NewGuid()))).Value;
        var closed = await SendAsync(new CloseShiftCommand(shiftA.Id, new CloseShiftRequest
        {
            Counts = new[] { await NotesAsync(500m, 1) }, RowVersion = (await SendAsync(new GetCurrentShiftQuery())).Value!.RowVersion,
        }));
        closed.IsSuccess.Should().BeTrue(closed.Error?.Message);

        Clock.Advance(TimeSpan.FromDays(1));
        var shiftB = await OpenShiftAsync(CounterB, v.CashierB, "cashierB", Roles.Cashier, await NotesAsync(500m, 1));
        AsManager(v, CounterB);
        var refund = await SendAsync(new RefundPaymentCommand(bill.Id, new RefundRequest
        {
            PaymentId = paid.Payments.Single().Id, Amount = 125m, Reason = "Wrong dish", RowVersion = paid.RowVersion,
        }, Guid.NewGuid()));
        refund.IsSuccess.Should().BeTrue(refund.Error?.Message);

        var refundRow = await QueryAsync(db => db.Payments.SingleAsync(p => p.Amount < 0));
        refundRow.CashShiftId.Should().Be(shiftB.Id);
        var b = (await SendAsync(new GetShiftReportQuery(shiftB.Id))).Value;
        (b.ExpectedCash, b.CashRefunds).Should().Be((500m, 0m), "a card refund is not cash out of the drawer");
        b.Shift.CardRefunds.Should().Be(125m);

        var refundDay = new DateOnly(2026, 10, 8);
        var report = (await SendAsAdminAsync(new GetPaymentsReportQuery(new ReportQuery { From = refundDay, To = refundDay }))).Value;
        var card = report.Single(r => r.Method == "Card");
        (card.Payments, card.Amount, card.Refunds, card.RefundAmount).Should().Be((0, 0m, 1, 125m), "the sale is on its own day, the refund on the day it was paid out");
    }

    // PAY-004 / duplicate-payment guard: the printer failing after a payment changes nothing about the money, and neither does the retry.
    [Fact]
    public async Task AReceiptThatDidNotPrint_ChangesNoMoney_AReplayedPaymentIsTakenOnce_AndANewKeyOnASettledBillIsRefused()
    {
        var v = await VenueAsync();
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 1));
        var bill = await BillAsync(v, v.Tables[0]);
        AsCashierA(v);
        var key = Guid.NewGuid();
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 525m), key))).Value;
        var paymentId = paid.Payments.Single().Id;

        var failed = await SendAsync(new RecordReceiptPrintCommand(paymentId, new RecordReceiptPrintRequest { Status = ReceiptPrintStatus.Failed }));
        failed.Value.Payments.Single().ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.Failed);
        (failed.Value.Status, failed.Value.PaidAmount, failed.Value.BalanceDue).Should().Be((BillStatus.Settled, 525m, 0m));

        // The cashier presses PAY again because "the receipt did not come out": same key = the same payment, a new key = refused.
        var replay = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 525m), key));
        replay.IsSuccess.Should().BeTrue(replay.Error?.Message);
        replay.Value.Payments.Should().ContainSingle();
        var second = await SendAsync(new AddPaymentCommand(bill.Id, Cash(failed.Value, 525m), Guid.NewGuid()));
        second.IsFailure.Should().BeTrue();
        second.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        (await QueryAsync(db => db.Payments.CountAsync())).Should().Be(1);
        (await SendAsync(new GetShiftReportQuery(shift.Id))).Value.ExpectedCash.Should().Be(1025m);

        // A reprint that works clears the flag; a late "failed" never takes it back.
        (await SendAsync(new RecordReceiptPrintCommand(paymentId, new RecordReceiptPrintRequest { Status = ReceiptPrintStatus.Printed }))).Value
            .Payments.Single().ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.Printed);
        (await SendAsync(new RecordReceiptPrintCommand(paymentId, new RecordReceiptPrintRequest { Status = ReceiptPrintStatus.Failed }))).Value
            .Payments.Single().ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.Printed);
    }
}
