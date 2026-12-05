using HotelPOS.Contracts.Gst;
using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Billing;

public static class BillingLimits
{
    public const int NameMaxLength = 100;
    public const int CodeMaxLength = 20;
    public const int ReasonMaxLength = 300;
    public const int ReferenceMaxLength = 100;
    public const int CustomerNameMaxLength = 100;
    public const int PhoneMaxLength = 20;
    public const int GstinMaxLength = 20;
    public const int LegalNameMaxLength = 200;
    public const int SearchMaxLength = 50;
    public const decimal MaxAmount = 10_000_000m;
    public const int ClaimMinutes = 5;
}

public static class PaymentMethodCodes
{
    public const string Cash = "CASH";
    public const string Card = "CARD";
    public const string Upi = "UPI";
    public const string Wallet = "WALLET";
}

// Action types an approval token is bound to (POST /api/auth/approval).
public static class ApprovalActions
{
    public const string Discount = "discount";
    public const string Void = "void";
    public const string Refund = "refund";
    public const string Reopen = "reopen";
    public const string CashVariance = "cash-variance";
    public const string PayOut = "pay-out";
    public const string ReopenShift = "reopen-shift";
    public const string ReopenDay = "reopen-day";

    // Phase 10: taking or refunding money with no open shift of the caller (BD-07), and reversing a payment on an
    // unsettled invoice (BD-16). Held by the holders of shift.manage and billing.refund until the owner wants own permissions.
    public const string NoShift = "no-shift";
    public const string PaymentReverse = "payment-reverse";

    public static IReadOnlyList<string> All { get; } = new[] { Discount, Void, Refund, Reopen, CashVariance, PayOut, ReopenShift, ReopenDay, NoShift, PaymentReverse };
}

public sealed record ManagerApprovalDto
{
    public string? ApproverUsername { get; init; }
    public string? ApproverPassword { get; init; }
    public string? ApprovalToken { get; init; }
}

public sealed record BillSummaryDto
{
    // 0 for an unsplit bill or the first part of a split one; 1, 2 ... for the other parts (A, B, C ...).
    public int SplitIndex { get; init; }

    public int Id { get; init; }
    public int BillNumber { get; init; }
    public string? InvoiceNumber { get; init; }
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? SeatingLabel { get; init; }
    public OrderType OrderType { get; init; } = OrderType.DineIn;
    public string WaiterName { get; init; } = string.Empty;
    public BillStatus Status { get; init; }
    public PaymentStatus PaymentStatus { get; init; }
    public decimal GrandTotal { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal RefundedAmount { get; init; }
    public DateTime RequestedAtUtc { get; init; }
    public DateTime? SettledAtUtc { get; init; }
    public DateTime? VoidedAtUtc { get; init; }
    public string? ClaimedByDevice { get; init; }
    public string? ClaimedByUser { get; init; }
    public DateTime? ClaimExpiresAtUtc { get; init; }
}

public sealed record BillItemDto
{
    // The seat the dish was ordered for ("4A"); null = the whole table. Used to split a table's bill by seat.
    public string? SeatCode { get; init; }

    public int Id { get; init; }
    public int OrderItemId { get; init; }
    public string ItemName { get; init; } = string.Empty;

    // The portion sold, frozen on the bill; null for an item with a single price. DisplayName: "Chicken Biryani (Half)".
    public string? PortionName { get; init; }
    public decimal? PortionQuantity { get; init; }
    public string? PortionUnit { get; init; }

    // PX-BILLING (audit 4): never blank. The server fills it; a payload without it (an older server, a hand-built line)
    // falls back to the frozen item name and portion, so a line never reads "2 ×" with no dish.
    public string DisplayName
    {
        get => string.IsNullOrWhiteSpace(_displayName) ? Menu.ItemDisplayName.Compose(ItemName, PortionName) : _displayName;
        init => _displayName = value;
    }

    private readonly string _displayName = string.Empty;
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal ModifiersAmount { get; init; }
    public decimal LineSubtotal { get; init; }
    public decimal DiscountShare { get; init; }
    public decimal TaxRatePercent { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal LineTotal { get; init; }
    public bool IsParcel { get; init; }
    public decimal PackagingCharge { get; init; }

    // True: PackagingCharge is charged once on the line and UnitPrice is the food price alone. False (older lines): UnitPrice already holds the packaging per unit.
    public bool PackagingPerLine { get; init; }
    public string? ModifiersSummary { get; init; }

    // Phase 10 (BIL-007): HSN/SAC frozen when the bill was requested; null on bills older than that (readers use the menu item).
    public string? HsnSac { get; init; }

    // Phase 10 (BIL-005, BD-13): the discount given on this line before the bill-level discount. Included in DiscountShare.
    public decimal ItemDiscountAmount { get; init; }
    public string? ItemDiscountReason { get; init; }
    public int? ItemDiscountApprovedBy { get; init; }
}

public sealed record TaxBreakupDto
{
    public string Label { get; init; } = string.Empty;
    public decimal RatePercent { get; init; }
    public decimal TaxableAmount { get; init; }
    public decimal TaxAmount { get; init; }
}

public sealed record PaymentDto
{
    public int Id { get; init; }
    public int PaymentMethodId { get; init; }
    public string MethodName { get; init; } = string.Empty;
    public string MethodCode { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public decimal? TenderedAmount { get; init; }
    public decimal? ChangeAmount { get; init; }
    public string? Reference { get; init; }
    public PaymentRecordStatus Status { get; init; }
    public string ReceivedBy { get; init; } = string.Empty;
    public DateTime PaidAtUtc { get; init; }
    public int? RefundOfPaymentId { get; init; }
    public string? RefundReason { get; init; }
    public decimal RefundableAmount { get; init; }
    public ReceiptPrintStatus ReceiptPrintStatus { get; init; }

    // Phase 10 (BIL-002): a negative row that undoes a payment taken by mistake on an invoice that is not yet paid in full.
    public bool IsReversal { get; init; }

    // Phase 10 (BIL-002): the payment can be reversed now (invoice Finalized, payment not yet returned).
    public bool CanReverse { get; init; }

    // Phase 49 (PAY-003): Pending rows wait for VerifyPayment and are not counted anywhere; Verified/Failed show the outcome.
    public PaymentVerificationStatus VerificationStatus { get; init; }

    public string? ExternalTxnId { get; init; }

    public bool CanVerify { get; init; }
}

public sealed record BillDetailDto
{
    // Split bill: this part's index (0 = A) and every live part of the same order, this one included.
    public int SplitIndex { get; init; }
    public IReadOnlyList<int> SiblingBillIds { get; init; } = Array.Empty<int>();

    public int Id { get; init; }
    public int BillNumber { get; init; }
    public string? InvoiceNumber { get; init; }
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public int? TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? SeatingLabel { get; init; }
    public bool ShowChairColumn { get; init; }
    public OrderType OrderType { get; init; } = OrderType.DineIn;
    public int WaiterId { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public int GuestCount { get; init; }
    public BillStatus Status { get; init; }
    public PaymentStatus PaymentStatus { get; init; }
    public IReadOnlyList<BillItemDto> Items { get; init; } = Array.Empty<BillItemDto>();
    public decimal Subtotal { get; init; }
    public decimal ParcelCharges { get; init; }
    public decimal FoodSubtotal { get; init; }
    public DateOnly? BusinessDay { get; init; }
    public string? RestaurantName { get; init; }
    public string? RestaurantAddress { get; init; }
    public string? RestaurantPhone { get; init; }
    public string? RestaurantGstin { get; init; }
    public string CurrencySymbol { get; init; } = "₹";
    public int? DiscountId { get; init; }
    public string? DiscountName { get; init; }
    public DiscountType? DiscountType { get; init; }
    public decimal? DiscountValue { get; init; }
    public decimal DiscountAmount { get; init; }
    public string? DiscountReason { get; init; }
    public string? DiscountApprovedBy { get; init; }

    // Phase 10 (BIL-005): total of the line discounts (already inside every line DiscountShare, not in DiscountAmount).
    public decimal ItemDiscountAmount { get; init; }

    // Phase 10 (BIL-006, BD-14): the supply is inter-state, so TaxBreakup is one IGST row instead of CGST + SGST.
    public bool IsInterState { get; init; }

    // Phase 10 (BIL-004, BD-12): a part of a split bill keeps the grand total of the bill it was split from, for the audit.
    public decimal? SplitOriginalGrandTotal { get; init; }
    public decimal TaxableAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public IReadOnlyList<TaxBreakupDto> TaxBreakup { get; init; } = Array.Empty<TaxBreakupDto>();
    public decimal RoundOff { get; init; }
    public decimal GrandTotal { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal RefundedAmount { get; init; }
    public decimal BalanceDue { get; init; }
    public IReadOnlyList<PaymentDto> Payments { get; init; } = Array.Empty<PaymentDto>();
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? CustomerGstin { get; init; }
    public string? CustomerLegalName { get; init; }
    public string? CustomerStateCode { get; init; }
    public string? PlaceOfSupply { get; init; }
    public GstSupplyType? SupplyType { get; init; }
    public string? ClaimedByDevice { get; init; }
    public string? ClaimedByUser { get; init; }
    public DateTime? ClaimExpiresAtUtc { get; init; }
    public bool IsClaimedByMe { get; init; }
    public DateTime RequestedAtUtc { get; init; }
    public DateTime? FinalizedAtUtc { get; init; }
    public DateTime? SettledAtUtc { get; init; }
    public string? SettledBy { get; init; }
    public DateTime? VoidedAtUtc { get; init; }
    public string? VoidReason { get; init; }
    public DateTime ServerTimeUtc { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record ClaimBillRequest
{
    public bool Override { get; init; }
}

public sealed record ApplyDiscountRequest
{
    public int? DiscountId { get; init; }
    public DiscountType? Type { get; init; }
    public decimal? Value { get; init; }
    public string? Reason { get; init; }
    public ManagerApprovalDto? Approval { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record UpdateCustomerRequest
{
    public string? Name { get; init; }
    public string? Phone { get; init; }
    public string? Gstin { get; init; }
    public string? LegalName { get; init; }
    public string? StateCode { get; init; }
    public string? PlaceOfSupply { get; init; }

    // A customer picked from the customer list: the server copies its details onto the bill (Name, Phone, Gstin,
    // LegalName and StateCode are then ignored; PlaceOfSupply still applies). The bill keeps its own copy, not a link.
    public int? CustomerId { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record BillActionRequest
{
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record AddPaymentRequest
{
    public int PaymentMethodId { get; init; }
    public decimal Amount { get; init; }
    public decimal? Tendered { get; init; }
    public string? Reference { get; init; }
    public string RowVersion { get; init; } = string.Empty;

    // Phase 10 (BD-07): record the payment with no open shift of the signed-in cashier. Needs a manager (shift.manage) approval
    // in NoShiftApproval - or a signed-in manager - and is audited. Older clients never send it and keep getting SHIFT_REQUIRED.
    public bool WithoutShift { get; init; }
    public ManagerApprovalDto? NoShiftApproval { get; init; }
}

public sealed record RefundRequest
{
    public int PaymentId { get; init; }
    public decimal Amount { get; init; }
    public string Reason { get; init; } = string.Empty;
    public ManagerApprovalDto? Approval { get; init; }
    public string RowVersion { get; init; } = string.Empty;

    // Only used when this refund returns the whole bill: what happens to the food (see StockDisposition).
    public Enums.StockDisposition? FoodDisposition { get; init; }

    // Phase 10: refund with no open shift (a manager, after day-end or at the back office); audited.
    public bool WithoutShift { get; init; }
}

// Phase 10 (BIL-002, BD-16): undoes a payment taken by mistake (wrong method) on a Finalized invoice so it can be taken again,
// reopened or voided. Needs a manager approval (payment-reverse) unless a manager is signed in. Cash goes back from the current shift.
public sealed record ReversePaymentRequest
{
    public int PaymentId { get; init; }
    public string Reason { get; init; } = string.Empty;
    public ManagerApprovalDto? Approval { get; init; }
    public bool WithoutShift { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

// Phase 10 (BIL-005, BD-13): a discount on one line, applied before the bill-level discount.
public sealed record SetItemDiscountRequest
{
    public int BillItemId { get; init; }
    public DiscountType Type { get; init; }
    public decimal Value { get; init; }
    public string? Reason { get; init; }
    public ManagerApprovalDto? Approval { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record VoidBillRequest
{
    public string Reason { get; init; } = string.Empty;
    public ManagerApprovalDto? Approval { get; init; }
    public string RowVersion { get; init; } = string.Empty;

    // What happens to the food already sent to the kitchen. Left empty: it goes back on the count when the kitchen had
    // not started it, and is written off when it had.
    public Enums.StockDisposition? FoodDisposition { get; init; }
}

// Splits a table's bill into separate bills (one per guest or seat group). Every part lists the bill lines that move
// to a NEW bill; whatever is not listed stays on the bill being split. Nothing is split after the bill is finalized.
public sealed record SplitBillRequest
{
    public IReadOnlyList<SplitBillPart> Parts { get; init; } = Array.Empty<SplitBillPart>();
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record SplitBillPart
{
    // Whole lines to move. Older clients send only this.
    public IReadOnlyList<int> BillItemIds { get; init; } = Array.Empty<int>();

    // Phase 10 (BIL-004): part of a line (2 of 3 naans); a Quantity below the line quantity leaves the rest on this bill.
    public IReadOnlyList<SplitBillLine> Lines { get; init; } = Array.Empty<SplitBillLine>();
}

public sealed record SplitBillLine
{
    public int BillItemId { get; init; }
    public int Quantity { get; init; }
}

public static class BillParts
{
    public const int MaxParts = 9;

    // 0 -> "A", 1 -> "B" ...
    public static string Letter(int splitIndex) => ((char)('A' + Math.Clamp(splitIndex, 0, 25))).ToString();
}

public sealed record ReopenBillRequest
{
    public string? Reason { get; init; }
    public ManagerApprovalDto? Approval { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record ClosedBillQuery
{
    public DateOnly? Date { get; init; }
    public string? Search { get; init; }
}

public sealed record DiscountDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public DiscountType Type { get; init; }
    public decimal Value { get; init; }
    public bool RequiresApproval { get; init; }
    public bool IsActive { get; init; }
}

public sealed record SaveDiscountRequest
{
    public string Name { get; init; } = string.Empty;
    public DiscountType Type { get; init; }
    public decimal Value { get; init; }
    public bool RequiresApproval { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed record PaymentMethodDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public bool RequiresReference { get; init; }
    public bool IsCash { get; init; }
    public int SortOrder { get; init; }
    public bool IsActive { get; init; }

    // Phase 10 (PAY-003): Manual until a gateway exists.
    public PaymentVerification Verification { get; init; }
}

public sealed record SavePaymentMethodRequest
{
    public string Name { get; init; } = string.Empty;
    public string Code { get; init; } = string.Empty;
    public bool RequiresReference { get; init; }
    public int SortOrder { get; init; }
    public bool IsActive { get; init; } = true;

    // Phase 10 (PAY-003): null keeps the current value (Manual for a new method).
    public PaymentVerification? Verification { get; init; }
}

public sealed record OrderBillDto
{
    public int Id { get; init; }
    public int BillNumber { get; init; }
    public string? InvoiceNumber { get; init; }
    public BillStatus Status { get; init; }
    public PaymentStatus PaymentStatus { get; init; }
    public decimal GrandTotal { get; init; }
    public decimal PaidAmount { get; init; }
}

// Phase 10 (BIL-007, RPT-006): who sold, as printed on the invoice when it was issued. Stored as JSON on the bill.
public sealed record BillSellerSnapshot
{
    public string? Name { get; init; }
    public string? Address { get; init; }
    public string? Phone { get; init; }
    public string? Gstin { get; init; }
    public string? StateCode { get; init; }
}

// Phase 49 (PAY-003): confirms or rejects a Pending gateway payment. Only a Verified payment counts toward the bill.
public sealed record VerifyPaymentRequest
{
    public bool Verified { get; init; } = true;
    public string? ExternalTxnId { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

// Phase 49 (BIL-004): how one bill is paid in several shares (a table that splits the cheque). Nothing is saved; each share is then
// taken as an ordinary payment, so the existing balance, shift and settle rules apply to every share.
public enum PaymentPlanMode
{
    Equal = 0,
    ByAmount = 1,
}

public sealed record PaymentPlanDto
{
    public PaymentPlanMode Mode { get; init; }
    public decimal BalanceDue { get; init; }
    public IReadOnlyList<PaymentShareDto> Shares { get; init; } = Array.Empty<PaymentShareDto>();

    // Balance still uncovered by the shares (ByAmount while the cashier is typing); 0 when the plan covers the bill exactly.
    public decimal Remaining { get; init; }

    public bool IsComplete { get; init; }
}

public sealed record PaymentShareDto
{
    public int Index { get; init; }
    public decimal Amount { get; init; }
}
