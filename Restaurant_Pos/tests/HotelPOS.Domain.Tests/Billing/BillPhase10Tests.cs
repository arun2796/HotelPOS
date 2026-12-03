using System.Reflection;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Billing;

// Phase 19 wave A: bill rules added in Phases 10 and 49 that had no domain test (BIL-002, BIL-004, BIL-005, PAY-003, PAY-004, BIL-008, PERF-001).
public class BillPhase10Tests
{
    private static readonly DateTime Now = new(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Counter = Guid.NewGuid();

    private readonly PaymentMethod _cash = Method(1, "Cash", "CASH", false);
    private readonly PaymentMethod _upi = Method(2, "UPI", "UPI", true);
    private readonly PaymentMethod _gateway = Method(3, "Online", "ONLINE", true, PaymentVerification.Gateway);

    // ---- line discount (BD-13, BIL-005) ----

    [Fact]
    public void ItemDiscount_ComesOffTheLineFirst_AndTheBillDiscountWorksOnWhatIsLeft()
    {
        var bill = NewBill(roundOff: false);
        var biryani = bill.Items.Single(i => i.OrderItemId == 1);

        bill.SetItemDiscount(biryani.Id, DiscountType.Percentage, 10m, " Birthday ", false, approvedBy: 7);

        biryani.ItemDiscountAmount.Should().Be(50m);
        biryani.ItemDiscountReason.Should().Be("Birthday");
        biryani.ItemDiscountApprovedBy.Should().Be(7);
        bill.ItemDiscountAmount.Should().Be(50m);
        bill.GrandTotal.Should().Be(577.50m, "taxable 550 at 5%");

        bill.ApplyDiscount(null, DiscountType.Percentage, 10m, "Regular", null, false);

        bill.DiscountAmount.Should().Be(55m, "10% of the 550 left after the line discount");
        bill.Items.Sum(i => i.DiscountShare).Should().Be(105m, "line discount plus bill discount shares");
        bill.TaxableAmount.Should().Be(495m);
        bill.GrandTotal.Should().Be(519.75m);
    }

    [Fact]
    public void ItemDiscount_FixedAmount_ZeroRemoves_AndMoreThanTheLineIsRefused()
    {
        var bill = NewBill(roundOff: false);
        var naan = bill.Items.Single(i => i.OrderItemId == 2);

        bill.SetItemDiscount(naan.Id, DiscountType.FixedAmount, 40m, "Cold", false);
        naan.ItemDiscountAmount.Should().Be(40m);

        bill.Invoking(b => b.SetItemDiscount(naan.Id, DiscountType.FixedAmount, 100.01m, "Too much", false))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.ValidationError);
        naan.ItemDiscountAmount.Should().Be(40m, "a refused change leaves the line as it was");

        bill.SetItemDiscount(naan.Id, DiscountType.Percentage, 0m, null, false);
        naan.ItemDiscountAmount.Should().Be(0m);
        naan.ItemDiscountReason.Should().BeNull();
        naan.ItemDiscountApprovedBy.Should().BeNull();
        bill.GrandTotal.Should().Be(630m);
    }

    [Fact]
    public void ItemDiscount_UnknownLine_And_AfterFinalize_AreRefused()
    {
        var bill = NewBill(roundOff: false);
        bill.Invoking(b => b.SetItemDiscount(9999, DiscountType.FixedAmount, 1m, null, false))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.NotFound);

        var line = bill.Items.First();
        bill.Finalize("INV-1", 1, Now);
        bill.Invoking(b => b.SetItemDiscount(line.Id, DiscountType.FixedAmount, 1m, null, false))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void FixedBillDiscount_IsCheckedAgainstTheSubtotalAfterLineDiscounts()
    {
        var bill = NewBill(roundOff: false);
        bill.SetItemDiscount(bill.Items.Single(i => i.OrderItemId == 1).Id, DiscountType.FixedAmount, 100m, "x", false);

        bill.Invoking(b => b.ApplyDiscount(null, DiscountType.FixedAmount, 501m, "x", null, false)).Should().Throw<DomainException>();
        bill.ApplyDiscount(null, DiscountType.FixedAmount, 500m, "x", null, false);
        bill.GrandTotal.Should().Be(0m, "everything is discounted away");
    }

    // ---- split by quantity (BIL-004, BD-12) ----

    [Fact]
    public void SplitOff_ByQuantity_MovesPartOfALine_AndTheLineDiscountFollowsTheUnits()
    {
        var bill = NewBill(roundOff: false);
        var naan = bill.Items.Single(i => i.OrderItemId == 2);
        bill.SetItemDiscount(naan.Id, DiscountType.FixedAmount, 40m, "Cold", false);
        var originalTotal = bill.GrandTotal;

        var sibling = bill.SplitOff(new[] { (naan.Id, (int?)1) }, 1, false);

        naan.Quantity.Should().Be(3);
        naan.ItemDiscountAmount.Should().Be(30m);
        var moved = sibling.Items.Should().ContainSingle().Subject;
        moved.OrderItemId.Should().Be(2);
        moved.Quantity.Should().Be(1);
        moved.ItemDiscountAmount.Should().Be(10m);
        (bill.GrandTotal + sibling.GrandTotal).Should().Be(originalTotal);
        bill.SplitOriginalGrandTotal.Should().Be(originalTotal);
        sibling.SplitOriginalGrandTotal.Should().Be(originalTotal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(5)]
    public void SplitOff_ByQuantity_RefusesAnOutOfRangeQuantity(int quantity)
    {
        var bill = NewBill(roundOff: false);
        var naan = bill.Items.Single(i => i.OrderItemId == 2);

        bill.Invoking(b => b.SplitOff(new[] { (naan.Id, (int?)quantity) }, 1, false))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.ValidationError);
        naan.Quantity.Should().Be(4);
    }

    [Fact]
    public void SplitOff_TheWholeQuantityOfEveryLine_StillLeavesOneLineBehind()
    {
        var bill = NewBill(roundOff: false);
        var all = bill.Items.Select(i => (i.Id, (int?)i.Quantity)).ToList();

        bill.Invoking(b => b.SplitOff(all, 1, false)).Should().Throw<DomainException>().WithMessage("*At least one line must stay*");
    }

    // ---- payment reversal (BIL-002, BD-16) ----

    [Fact]
    public void ReversePayment_TakesTheMoneyBack_AndTheInvoiceCanBePaidAgain()
    {
        var bill = Finalized();
        var wrong = Pay(bill, _upi, 300m, reference: "UPI-1");
        wrong.Id = 41;
        bill.CanReverse(wrong).Should().BeTrue();

        var reversal = bill.ReversePayment(41, "  Wrong method ", 1, Counter, Guid.NewGuid(), Now);

        reversal.Amount.Should().Be(-300m);
        reversal.IsReversal.Should().BeTrue();
        reversal.RefundOfPaymentId.Should().Be(41);
        wrong.Status.Should().Be(PaymentRecordStatus.Refunded);
        bill.PaidAmount.Should().Be(0m);
        bill.PaymentStatus.Should().Be(PaymentStatus.Pending);
        bill.Status.Should().Be(BillStatus.Finalized);
        bill.CanReverse(wrong).Should().BeFalse("it was returned");

        Pay(bill, _cash, 630m);
        bill.Status.Should().Be(BillStatus.Settled);
    }

    [Fact]
    public void ReversePayment_OfOnePartPayment_LeavesTheOtherPaymentCounting()
    {
        var bill = Finalized();
        Pay(bill, _cash, 200m).Id = 51;
        Pay(bill, _upi, 100m, reference: "R").Id = 52;

        bill.ReversePayment(52, "Typo", 1, Counter, Guid.NewGuid(), Now);

        bill.PaidAmount.Should().Be(200m);
        bill.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);
        bill.Invoking(b => b.ReversePayment(52, "Again", 1, Counter, Guid.NewGuid(), Now))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.PaymentNotReversible);
    }

    [Fact]
    public void ReversePayment_NeedsAReason_AFinalizedInvoice_AndAPaymentOfThisBill()
    {
        var bill = Finalized();
        Pay(bill, _cash, 100m).Id = 61;

        bill.Invoking(b => b.ReversePayment(61, "  ", 1, Counter, Guid.NewGuid(), Now))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.ValidationError);
        bill.Invoking(b => b.ReversePayment(999, "x", 1, Counter, Guid.NewGuid(), Now))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.NotFound);
        bill.PaidAmount.Should().Be(100m);

        var paid = Finalized();
        Pay(paid, _cash, 630m).Id = 62;
        paid.Invoking(b => b.ReversePayment(62, "x", 1, Counter, Guid.NewGuid(), Now))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.PaymentNotReversible).WithMessage("*Refund the payment instead*");

        var open = NewBill();
        open.Invoking(b => b.ReversePayment(1, "x", 1, Counter, Guid.NewGuid(), Now))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.PaymentNotReversible);
    }

    // ---- verification of gateway payments (PAY-003) ----

    [Fact]
    public void GatewayPayment_WaitsAsPending_AndDoesNotCountUntilVerified()
    {
        var bill = Finalized();

        var payment = Pay(bill, _gateway, 630m, reference: "GW-1");
        payment.Id = 71;

        payment.VerificationStatus.Should().Be(PaymentVerificationStatus.Pending);
        payment.IsPendingVerification.Should().BeTrue();
        payment.Status.Should().Be(PaymentRecordStatus.Voided, "no total counts it while it waits");
        bill.PaidAmount.Should().Be(0m);
        bill.Status.Should().Be(BillStatus.Finalized);
        bill.RefundableAmount(payment).Should().Be(0m);
        bill.CanReverse(payment).Should().BeFalse();

        var verified = bill.VerifyPayment(71, true, " TXN-9 ", 1, Now);

        verified.VerificationStatus.Should().Be(PaymentVerificationStatus.Verified);
        verified.ExternalTxnId.Should().Be("TXN-9");
        verified.Status.Should().Be(PaymentRecordStatus.Completed);
        bill.PaidAmount.Should().Be(630m);
        bill.Status.Should().Be(BillStatus.Settled);
        bill.RefundableAmount(verified).Should().Be(630m);
    }

    [Fact]
    public void GatewayPayment_Rejected_NeverCounts_AndCannotBeVerifiedTwice()
    {
        var bill = Finalized();
        Pay(bill, _gateway, 100m, reference: "GW-2").Id = 72;

        var failed = bill.VerifyPayment(72, false, "BANK-DECLINED", 1, Now);

        failed.VerificationStatus.Should().Be(PaymentVerificationStatus.Failed);
        failed.ExternalTxnId.Should().Be("BANK-DECLINED");
        bill.PaidAmount.Should().Be(0m);
        bill.Invoking(b => b.VerifyPayment(72, true, null, 1, Now))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void SettlingByOtherMoney_FailsEveryStillPendingGatewayPayment()
    {
        var bill = Finalized();
        var pending = Pay(bill, _gateway, 630m, reference: "GW-3");
        pending.Id = 73;

        Pay(bill, _cash, 630m);

        bill.Status.Should().Be(BillStatus.Settled);
        pending.VerificationStatus.Should().Be(PaymentVerificationStatus.Failed);
        bill.PaidAmount.Should().Be(630m);
    }

    [Fact]
    public void VerifyingAPendingPayment_ThatNoLongerFits_IsRefused()
    {
        var bill = Finalized();
        Pay(bill, _gateway, 500m, reference: "GW-4").Id = 74;
        Pay(bill, _cash, 400m);

        bill.Invoking(b => b.VerifyPayment(74, true, null, 1, Now))
            .Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.PaymentExceedsBalance);
        bill.PaidAmount.Should().Be(400m);
    }

    [Fact]
    public void ManualAndCashMethods_AreNeverPending()
    {
        var bill = Finalized();
        var upi = Pay(bill, _upi, 100m, reference: "U1");
        upi.VerificationStatus.Should().Be(PaymentVerificationStatus.NotRequired);
        upi.Status.Should().Be(PaymentRecordStatus.Completed);

        var cashAsGateway = Method(9, "Cash", "CASH", false, PaymentVerification.Gateway);
        Pay(bill, cashAsGateway, 100m).VerificationStatus.Should().Be(PaymentVerificationStatus.NotRequired, "cash is never verified by a gateway");
    }

    [Fact]
    public void VoidingAnUnpaidBill_FailsItsPendingGatewayPayments()
    {
        var bill = Finalized();
        var pending = Pay(bill, _gateway, 100m, reference: "GW-5");
        pending.Id = 75;
        bill.PaidAmount.Should().Be(0m);

        bill.Void("Customer left", Now);

        bill.Status.Should().Be(BillStatus.Voided);
        pending.VerificationStatus.Should().Be(PaymentVerificationStatus.Failed);
    }

    [Fact]
    public void ReceiptPrintStatus_StartsNotRequested_AndIsRecordedWithoutTouchingTheMoney()
    {
        var bill = Finalized();
        var payment = Pay(bill, _cash, 630m);
        payment.ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.NotRequested);

        payment.RecordReceiptPrint(ReceiptPrintStatus.Failed);
        payment.RecordReceiptPrint(ReceiptPrintStatus.Printed);

        payment.ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.Printed);
        payment.Amount.Should().Be(630m);
    }

    // ---- gap-free invoice numbers: the pure parts (BIL-008, PERF-001) ----

    [Fact]
    public void FinalizeWithoutNumber_ThenAssign_GivesTheNumberOnceAndOnlyToAFinalizedBill()
    {
        var bill = NewBill();
        bill.Invoking(b => b.AssignInvoiceNumber("INV-1")).Should().Throw<DomainException>("an open bill has no invoice");

        bill.FinalizeWithoutNumber(1, Now);
        bill.Status.Should().Be(BillStatus.Finalized);
        bill.InvoiceNumber.Should().BeNull();
        bill.FinalizedAt.Should().Be(Now);

        bill.AssignInvoiceNumber("INV-202610-000001");
        bill.InvoiceNumber.Should().Be("INV-202610-000001");
        bill.Invoking(b => b.AssignInvoiceNumber("INV-202610-000002")).Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.InvalidStateTransition);
        bill.InvoiceNumber.Should().Be("INV-202610-000001", "the number never changes once given");
    }

    [Fact]
    public void ABillWithNothingToPay_IsSettledAtOnce_AndStillTakesAnInvoiceNumber()
    {
        var bill = NewBill(roundOff: false);
        bill.ApplyDiscount(null, DiscountType.Percentage, 100m, "Complimentary", 7, false);

        bill.FinalizeWithoutNumber(1, Now);
        bill.AssignInvoiceNumber("INV-1");

        bill.Status.Should().Be(BillStatus.Settled);
        bill.InvoiceNumber.Should().Be("INV-1");
    }

    [Theory]
    [InlineData("Yearly", "FinancialYear", 2026, 4, 1, "FY2026")]
    [InlineData("Yearly", "FinancialYear", 2027, 3, 31, "FY2026")]
    [InlineData("Yearly", "financialyear", 2027, 4, 1, "FY2027")]
    [InlineData(null, "FinancialYear", 2027, 1, 15, "FY2026")]
    [InlineData("Yearly", "Calendar", 2027, 3, 31, "2027")]
    [InlineData("Yearly", null, 2027, 3, 31, "2027")]
    [InlineData("Monthly", "FinancialYear", 2027, 3, 31, "202703")]
    [InlineData("Never", "FinancialYear", 2027, 3, 31, "ALL")]
    public void PeriodKey_FinancialYearRestartsInApril_OnlyForTheYearlyPolicy(string? policy, string? yearly, int year, int month, int day, string expected)
    {
        InvoiceNumberFormatter.PeriodKey(policy, new DateTime(year, month, day), yearly).Should().Be(expected);
    }

    [Fact]
    public void Format_StillCarriesCalendarYearAndMonth_UnderTheFinancialYearPolicy()
    {
        // The number is unique whatever the policy because the counter key and the printed yyyyMM both differ across the April boundary.
        InvoiceNumberFormatter.Format("INV-", new DateTime(2027, 3, 31), 12).Should().Be("INV-202703-000012");
        InvoiceNumberFormatter.Format("INV-", new DateTime(2027, 4, 1), 1).Should().Be("INV-202704-000001");
        ((Action)(() => InvoiceNumberFormatter.Format(new string('P', 21), new DateTime(2027, 4, 1), 1))).Should().Throw<DomainException>();
        ((Action)(() => InvoiceNumberFormatter.Format("", new DateTime(2027, 4, 1), 0))).Should().Throw<DomainException>();
    }

    // ---- stamp and snapshot ----

    [Fact]
    public void StampSeller_KeepsTheFirstSnapshot_AndASplitSiblingInheritsIt()
    {
        var bill = NewBill();
        bill.StampSeller("{\"gstin\":\"A\"}");
        bill.StampSeller("{\"gstin\":\"B\"}");
        bill.SellerSnapshotJson.Should().Be("{\"gstin\":\"A\"}");

        var sibling = bill.SplitOff(new[] { bill.Items.First().Id }, 1, false);

        sibling.SellerSnapshotJson.Should().Be("{\"gstin\":\"A\"}");
    }

    // ---- helpers ----

    private static Bill NewBill(bool roundOff = true)
    {
        var order = new Order(new Table("T05", null, 1, 4), waiterId: 3, guestCount: 2, notes: null);
        order.ReplaceDraftItems(new[] { new OrderItem(1, "Biryani", 250m, 2, null, null, 5m, 1, Array.Empty<OrderItemModifier>()) });
        order.Submit(Now);
        var bill = new Bill(order, "T05", new[]
        {
            new BillLineInput(1, "Chicken Biryani", 2, 250m, 0m, 5m),
            new BillLineInput(2, "Butter Naan", 4, 25m, 0m, 5m),
        }, roundOff);

        // Ids are assigned by the database; give the lines some so they can be picked.
        var id = 1;
        foreach (var item in bill.Items)
        {
            typeof(BillItem).GetProperty(nameof(BillItem.Id), BindingFlags.Instance | BindingFlags.Public)!.SetValue(item, id++);
        }

        return bill;
    }

    private static Bill Finalized()
    {
        var bill = NewBill(roundOff: false);
        bill.Finalize("INV-202610-000001", 1, Now);
        return bill;
    }

    private Payment Pay(Bill bill, PaymentMethod method, decimal amount, string? reference = null) =>
        bill.AddPayment(method, amount, null, reference, userId: 1, Counter, Guid.NewGuid(), Now);

    private static PaymentMethod Method(int id, string name, string code, bool requiresReference, PaymentVerification verification = PaymentVerification.Manual)
    {
        var method = new PaymentMethod(name, code, requiresReference, id) { Id = id };
        method.SetVerification(verification);
        return method;
    }
}
