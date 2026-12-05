using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Shifts.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Billing;

// Phase 19: Phase 10 / Phase 49 bill rules that had no test: line discount with the worked GST example, split by quantity, payment
// reversal, gateway payment verification, and gap-free invoice numbers when the number is given out late (Phase 16).
// The biryani costs 250 and carries 5 % GST.
public class PaymentFlowTests : CashTestBase
{
    private static readonly ManagerApprovalDto Manager = new() { ApproverUsername = "managerx", ApproverPassword = "secret1" };

    public PaymentFlowTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    protected override bool OpensCounterShifts => true;

    private static int NumberOf(string? invoice) => int.Parse(invoice!.Split('-').Last());

    [Fact]
    public async Task LineDiscountThenBillDiscount_WorkedGstExample_TaxIsOnWhatIsLeft()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 4);
        bill.GrandTotal.Should().Be(1050m, "4 x 250 = 1000 plus 5 % GST");
        AsCashierA(v);

        var lined = await SendAsync(new SetItemDiscountCommand(bill.Id, new SetItemDiscountRequest
        {
            BillItemId = bill.Items.Single().Id, Type = DiscountType.Percentage, Value = 10m, Reason = "Regular guest", RowVersion = bill.RowVersion,
        }));
        lined.IsSuccess.Should().BeTrue(lined.Error?.Message);
        (lined.Value.ItemDiscountAmount, lined.Value.DiscountAmount, lined.Value.TaxableAmount, lined.Value.TaxAmount, lined.Value.GrandTotal)
            .Should().Be((100m, 0m, 900m, 45m, 945m), "the line discount is taken before tax and is not the bill-level discount");

        var both = await SendAsync(new ApplyBillDiscountCommand(bill.Id, new ApplyDiscountRequest { Type = DiscountType.Percentage, Value = 10m, Reason = "Loyalty", RowVersion = lined.Value.RowVersion }));
        both.IsSuccess.Should().BeTrue(both.Error?.Message);
        both.Value.DiscountAmount.Should().Be(90m, "10 % of what is left after the line discount");
        (both.Value.TaxableAmount, both.Value.TaxAmount).Should().Be((810m, 40.5m));
        both.Value.GrandTotal.Should().Be(851m, "850.50 rounds to the next rupee");
        both.Value.RoundOff.Should().Be(0.5m);
        (both.Value.TaxableAmount + both.Value.TaxAmount + both.Value.RoundOff).Should().Be(both.Value.GrandTotal);
    }

    [Fact]
    public async Task ALineDiscountAboveTheCashierLimit_NeedsAManager_AndRemembersWhoApproved()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 2);
        AsCashierA(v);
        var request = new SetItemDiscountRequest { BillItemId = bill.Items.Single().Id, Type = DiscountType.Percentage, Value = 25m, Reason = "Spilled", RowVersion = bill.RowVersion };

        var refused = await SendAsync(new SetItemDiscountCommand(bill.Id, request));
        var approved = await SendAsync(new SetItemDiscountCommand(bill.Id, request with { Approval = Manager }));

        refused.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        approved.IsSuccess.Should().BeTrue(approved.Error?.Message);
        approved.Value.Items.Single().ItemDiscountApprovedBy.Should().Be(v.Manager);
        approved.Value.ItemDiscountAmount.Should().Be(125m, "25 % of 500");
        (await AuditCountAsync("Bill.ItemDiscounted")).Should().Be(1, "only the approved change is on record as a discount");
    }

    [Fact]
    public async Task SplitByQuantity_KeepsTaxableAndTaxExact_AndTheTotalsWithinTheRoundOff()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 3);
        bill.GrandTotal.Should().Be(788m, "750 + 37.50 tax = 787.50, rounded up");
        AsCashierA(v);
        var lineId = bill.Items.Single().Id;

        var split = await SendAsync(new SplitBillCommand(bill.Id, new SplitBillRequest
        {
            RowVersion = bill.RowVersion,
            Parts = new[]
            {
                new SplitBillPart { Lines = new[] { new SplitBillLine { BillItemId = lineId, Quantity = 1 } } },
                new SplitBillPart { Lines = new[] { new SplitBillLine { BillItemId = lineId, Quantity = 1 } } },
            },
        }));

        split.IsSuccess.Should().BeTrue(split.Error?.Message);
        var parts = await QueryAsync(db => db.Bills.Where(b => b.OrderId == bill.OrderId)
            .Select(b => new { b.GrandTotal, b.TaxableAmount, b.TaxAmount, b.SplitOriginalGrandTotal, Quantity = b.Items.Sum(i => i.Quantity) }).ToListAsync());
        parts.Should().HaveCount(3);
        parts.Sum(p => p.Quantity).Should().Be(3, "no portion is lost or invented");
        parts.Sum(p => p.TaxableAmount).Should().Be(750m);
        parts.Sum(p => p.TaxAmount).Should().Be(37.5m);
        parts.Should().OnlyContain(p => p.SplitOriginalGrandTotal == 788m, "every part remembers what the bill was before the split");
        Math.Abs(parts.Sum(p => p.GrandTotal) - 788m).Should().BeLessThanOrEqualTo(1.5m, "each part rounds on its own (BD-12): at most half a rupee each");
    }

    // PX-BILLING (audit 1): combining used to pull in every part of a split order even when the cashier ticked only one of them,
    // so bills the counter never showed in its confirmation were withdrawn and merged. Now the command changes exactly the
    // chosen bills: leaving a part out is refused with nothing changed; ticking every part combines them all.
    [Fact]
    public async Task CombiningOnePartOfASplitBill_IsRefused_UntilEveryPartIsChosen()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 2);
        var other = await BillAsync(v, v.Tables[1], quantity: 1);
        AsCashierA(v);
        var split = await SendAsync(new SplitBillCommand(bill.Id, new SplitBillRequest
        {
            RowVersion = bill.RowVersion,
            Parts = new[] { new SplitBillPart { Lines = new[] { new SplitBillLine { BillItemId = bill.Items.Single().Id, Quantity = 1 } } } },
        }));
        split.IsSuccess.Should().BeTrue(split.Error?.Message);
        var parts = await QueryAsync(db => db.Bills.Where(b => b.OrderId == bill.OrderId && b.Status != BillStatus.Voided).OrderBy(b => b.Id).Select(b => b.Id).ToListAsync());
        parts.Should().HaveCount(2);
        // Owner decision 2026-12-05: the counter cashier combines waiting bills even though the orders belong to a waiter.
        AsCashierA(v);

        var partial = await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { other.Id, parts[1] } }));

        partial.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        partial.Error.Message.Should().Contain("split bill").And.Contain("Nothing was changed");
        (await QueryAsync(db => db.Bills.CountAsync(b => (b.OrderId == bill.OrderId || b.OrderId == other.OrderId) && b.Status == BillStatus.Open)))
            .Should().Be(3, "no bill was withdrawn");

        var all = await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { other.Id, parts[0], parts[1] } }));

        all.IsSuccess.Should().BeTrue(all.Error?.Message);
        all.Value.Items.Sum(i => i.Quantity).Should().Be(3, "both parts and the other order are on the one new bill");
        (await QueryAsync(db => db.Bills.CountAsync(b => (b.OrderId == bill.OrderId || b.OrderId == other.OrderId) && b.Status == BillStatus.Open)))
            .Should().Be(1);
    }

    // Owner decision 2026-12-05: two groups served by different waiters ask the counter for one bill. The cashier (billing.operate, no
    // orders.edit.any) may combine their waiting bills; that exception is the combine only — the cashier still cannot change either order.
    [Fact]
    public async Task ACashier_CombinesWaitingBillsOfTwoDifferentWaiters_ButStillCannotEditTheirOrders()
    {
        var v = await VenueAsync(tableCount: 3);
        var first = await BillAsync(v, v.Tables[0], quantity: 2);
        var waiterTwo = (await CreateUserAsync("waiter2", "secret2", Roles.Waiter)).Id;
        CurrentUser.SignIn(waiterTwo, "waiter2", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var secondOrder = await SendAsync(new HotelPOS.Application.Features.Orders.Commands.CreateOrderCommand(new HotelPOS.Contracts.Orders.CreateOrderRequest
        {
            TableId = v.Tables[1],
            GuestCount = 2,
            Items = new[] { new HotelPOS.Contracts.Orders.OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            Submit = true,
        }));
        secondOrder.IsSuccess.Should().BeTrue(secondOrder.Error?.Message);
        var second = await SendAsync(new RequestBillCommand(secondOrder.Value.Id));
        second.IsSuccess.Should().BeTrue(second.Error?.Message);
        var third = await BillAsync(v, v.Tables[2], quantity: 1);

        AsCashierA(v);
        var combined = await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { first.Id, second.Value.Id } }));

        combined.IsSuccess.Should().BeTrue(combined.Error?.Message);
        combined.Value.Items.Sum(i => i.Quantity).Should().Be(3, "both waiters' dishes are on the one bill");
        (await QueryAsync(db => db.Bills.CountAsync(b => (b.OrderId == first.OrderId || b.OrderId == secondOrder.Value.Id) && b.Status == BillStatus.Open)))
            .Should().Be(1);

        var edit = await SendAsync(new HotelPOS.Application.Features.Orders.Commands.AppendOrderItemsCommand(third.OrderId, new HotelPOS.Contracts.Orders.AppendOrderItemsRequest
        {
            Items = new[] { new HotelPOS.Contracts.Orders.OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }, Guid.NewGuid()));
        edit.IsSuccess.Should().BeFalse("combining is the only exception; the cashier does not edit a waiter's order");
    }

    [Fact]
    public async Task AReversedPartPayment_ReturnsTheMoney_ReopensTheBalance_AndTheInvoiceCanBePaidAgain()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0]);
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        var part = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 300m), Guid.NewGuid()))).Value;
        part.Status.Should().Be(BillStatus.Finalized);
        var paymentId = part.Payments.Single().Id;

        var noReason = await SendAsync(new ReversePaymentCommand(bill.Id, new ReversePaymentRequest { PaymentId = paymentId, Approval = Manager, RowVersion = part.RowVersion }, Guid.NewGuid()));
        var noApproval = await SendAsync(new ReversePaymentCommand(bill.Id, new ReversePaymentRequest { PaymentId = paymentId, Reason = "Wrong amount", RowVersion = part.RowVersion }, Guid.NewGuid()));
        var key = Guid.NewGuid();
        var request = new ReversePaymentRequest { PaymentId = paymentId, Reason = "Wrong amount", Approval = Manager, RowVersion = part.RowVersion };
        var reversed = await SendAsync(new ReversePaymentCommand(bill.Id, request, key));
        var replay = await SendAsync(new ReversePaymentCommand(bill.Id, request, key));

        noReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        noApproval.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        reversed.IsSuccess.Should().BeTrue(reversed.Error?.Message);
        (reversed.Value.PaidAmount, reversed.Value.BalanceDue, reversed.Value.Status).Should().Be((0m, 525m, BillStatus.Finalized));
        replay.IsSuccess.Should().BeTrue("the same key replays the stored answer");
        (await QueryAsync(db => db.Payments.CountAsync(p => p.IsReversal))).Should().Be(1, "a retry never reverses twice");
        var x = (await SendAsync(new GetShiftReportQuery(shift.Id))).Value;
        x.ExpectedCash.Should().Be(1000m, "the 300 went in and came back out of the same drawer");

        var again = await SendAsync(new AddPaymentCommand(bill.Id, Cash(reversed.Value, 525m), Guid.NewGuid()));
        again.IsSuccess.Should().BeTrue(again.Error?.Message);
        again.Value.Status.Should().Be(BillStatus.Settled);
        var settledReverse = await SendAsync(new ReversePaymentCommand(bill.Id, new ReversePaymentRequest
        {
            PaymentId = again.Value.Payments.Last(p => !p.IsReversal).Id, Reason = "Too late", Approval = Manager, RowVersion = again.Value.RowVersion,
        }, Guid.NewGuid()));
        settledReverse.Error!.Code.Should().Be(ErrorCodes.PaymentNotReversible, "a settled bill is refunded, not reversed");
    }

    [Fact]
    public async Task AGatewayPayment_WaitsPending_CountsOnlyOnceVerified_AndARejectedOneNeverCounts()
    {
        var v = await VenueAsync(2);
        var method = await SendAsync(new CreatePaymentMethodCommand(new SavePaymentMethodRequest
        {
            Name = "Gateway QR", Code = "GWQR", RequiresReference = true, SortOrder = 9, Verification = PaymentVerification.Gateway,
        }));
        method.IsSuccess.Should().BeTrue(method.Error?.Message);
        var bill = await BillAsync(v, v.Tables[0]);
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier);
        AsCashierA(v);

        var pending = await SendAsync(new AddPaymentCommand(bill.Id, new AddPaymentRequest
        {
            PaymentMethodId = method.Value.Id, Amount = 525m, Reference = "QR-1", RowVersion = bill.RowVersion,
        }, Guid.NewGuid()));

        pending.IsSuccess.Should().BeTrue(pending.Error?.Message);
        var row = pending.Value.Payments.Single();
        row.VerificationStatus.Should().Be(PaymentVerificationStatus.Pending);
        row.CanVerify.Should().BeTrue();
        (pending.Value.PaidAmount, pending.Value.BalanceDue, pending.Value.Status).Should().Be((0m, 525m, BillStatus.Finalized), "unconfirmed money is not paid");
        (await SendAsync(new GetShiftReportQuery(shift.Id))).Value.TotalCollections.Should().Be(0m);

        var noTxn = await SendAsync(new VerifyPaymentCommand(bill.Id, row.Id, new VerifyPaymentRequest { Verified = true, RowVersion = pending.Value.RowVersion }));
        var verified = await SendAsync(new VerifyPaymentCommand(bill.Id, row.Id, new VerifyPaymentRequest { Verified = true, ExternalTxnId = "BANK-789", RowVersion = pending.Value.RowVersion }));

        noTxn.Error!.Code.Should().Be(ErrorCodes.ValidationError, "confirming needs the transaction id");
        verified.IsSuccess.Should().BeTrue(verified.Error?.Message);
        (verified.Value.Status, verified.Value.PaidAmount).Should().Be((BillStatus.Settled, 525m));
        verified.Value.Payments.Single().ExternalTxnId.Should().Be("BANK-789");
        (await SendAsync(new GetShiftReportQuery(shift.Id))).Value.TotalCollections.Should().Be(525m, "it counts in the shift it was taken in, once confirmed");

        var second = await BillAsync(v, v.Tables[1]);
        var waiting = (await SendAsync(new AddPaymentCommand(second.Id, new AddPaymentRequest
        {
            PaymentMethodId = method.Value.Id, Amount = 525m, Reference = "QR-2", RowVersion = second.RowVersion,
        }, Guid.NewGuid()))).Value;
        var rejected = await SendAsync(new VerifyPaymentCommand(second.Id, waiting.Payments.Single().Id, new VerifyPaymentRequest { Verified = false, RowVersion = waiting.RowVersion }));

        rejected.IsSuccess.Should().BeTrue(rejected.Error?.Message);
        rejected.Value.Payments.Single().VerificationStatus.Should().Be(PaymentVerificationStatus.Failed);
        (rejected.Value.PaidAmount, rejected.Value.BalanceDue, rejected.Value.Status).Should().Be((0m, 525m, BillStatus.Finalized));
        (await SendAsync(new GetShiftReportQuery(shift.Id))).Value.TotalCollections.Should().Be(525m, "a rejected payment never counted");
    }

    [Fact]
    public async Task ParallelFirstPayments_GiveGapFreeInvoiceNumbers_EvenWhenOthersFailAfterTheFinalizeStep()
    {
        var v = await VenueAsync(tableCount: 12);
        var bills = new List<BillDetailDto>();
        foreach (var table in v.Tables)
        {
            bills.Add(await BillAsync(v, table, quantity: 1));
        }

        AsCashierA(v);
        // Even rows pay properly; odd rows ask for more than the bill (refused after the bill would have been finalized).
        var results = await Task.WhenAll(bills.Select((b, i) => SendAsync(new AddPaymentCommand(b.Id,
            i % 2 == 0 ? Cash(b, b.GrandTotal) : Card(b, 99999m), Guid.NewGuid()))));

        results.Where((_, i) => i % 2 != 0).Should().OnlyContain(r => r.IsFailure && r.Error!.Code == ErrorCodes.PaymentExceedsBalance);
        var paid = results.Where((_, i) => i % 2 == 0).ToList();
        paid.Should().OnlyContain(r => r.IsSuccess);
        paid.Select(r => NumberOf(r.Value.InvoiceNumber)).Should().BeEquivalentTo(Enumerable.Range(1, 6), "numbers 1..6 once each: none skipped by the failures, none repeated");
        (await QueryAsync(db => db.Bills.CountAsync(b => b.InvoiceNumber != null))).Should().Be(6);
        (await QueryAsync(db => db.Bills.Where(b => b.InvoiceNumber != null).Select(b => b.InvoiceNumber).Distinct().CountAsync())).Should().Be(6);
    }

    [Fact]
    public async Task AFailedFirstPayment_DoesNotUseUpTheNextInvoiceNumber()
    {
        var v = await VenueAsync();
        var failing = await BillAsync(v, v.Tables[0], quantity: 1);
        var good = await BillAsync(v, v.Tables[1], quantity: 1);
        AsCashierA(v);

        (await SendAsync(new AddPaymentCommand(failing.Id, Card(failing, 99999m), Guid.NewGuid()))).IsFailure.Should().BeTrue();
        var paid = await SendAsync(new AddPaymentCommand(good.Id, Cash(good, good.GrandTotal), Guid.NewGuid()));

        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        NumberOf(paid.Value.InvoiceNumber).Should().Be(1);
        (await QueryAsync(db => db.Bills.SingleAsync(b => b.Id == failing.Id))).InvoiceNumber.Should().BeNull();
    }
}
