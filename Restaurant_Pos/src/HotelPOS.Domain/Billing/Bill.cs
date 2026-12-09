using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Gst;
using HotelPOS.Domain.Gst;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Billing;

public sealed class Bill : BaseEntity, IHasRowVersion
{
    private readonly List<BillItem> _items = new();
    private readonly List<Payment> _payments = new();

    private Bill()
    {
    }

    public Bill(
        Order order,
        string tableCode,
        IEnumerable<BillLineInput> lines,
        bool roundOff,
        Guid? requestKey = null,
        bool? requestSplitBySeat = null)
    {
        OrderId = order.Id;
        TableCode = tableCode;
        WaiterId = order.WaiterId;
        Status = BillStatus.Open;
        PaymentStatus = PaymentStatus.Pending;
        RequestKey = requestKey is { } rk && rk != Guid.Empty ? rk : null;
        RequestSplitBySeat = RequestKey.HasValue ? requestSplitBySeat : null;
        _items.AddRange(lines.Where(l => !l.IsCancelled).Select(l => new BillItem(l)));
        if (_items.Count == 0)
        {
            throw new DomainException($"Order {order.OrderNumber} has nothing to bill. Cancel the order instead.");
        }

        Recalculate(roundOff);
    }

    public int BillNumber { get; private set; }

    // 0 for the bill RequestBill creates; 1, 2 ... for the parts split off it (see SplitOff).
    public int SplitIndex { get; private set; }

    public Guid? RequestKey { get; private set; }
    public bool? RequestSplitBySeat { get; private set; }

    public string? InvoiceNumber { get; private set; }
    public int OrderId { get; private set; }
    public string TableCode { get; private set; } = string.Empty;
    public string? BillLetter { get; private set; }
    public string? ChairNumbersCsv { get; private set; }
    public string? SeatingLabelSnapshot { get; private set; }
    public int WaiterId { get; private set; }
    public BillStatus Status { get; private set; }
    public PaymentStatus PaymentStatus { get; private set; }
    public decimal Subtotal { get; private set; }
    public int? DiscountId { get; private set; }
    public DiscountType? DiscountType { get; private set; }
    public decimal? DiscountValue { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public string? DiscountReason { get; private set; }
    public int? DiscountApprovedBy { get; private set; }
    public decimal TaxableAmount { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal RoundOff { get; private set; }
    public decimal GrandTotal { get; private set; }
    public decimal PaidAmount { get; private set; }
    public decimal RefundedAmount { get; private set; }

    // Seller name, address, GSTIN and state as they were when the invoice was issued (BIL-007, RPT-006); null before Phase 10.
    public string? SellerSnapshotJson { get; private set; }

    // The grand total of the bill this one was split from, kept for the audit trail (BD-12); null when never split.
    public decimal? SplitOriginalGrandTotal { get; private set; }

    // Discount given on single lines (BD-13); it is inside each line DiscountShare, not in DiscountAmount.
    public decimal ItemDiscountAmount => _items.Sum(i => i.ItemDiscountAmount);

    // Reserved for a later service-charge feature, so adding it needs no migration.
    public decimal? ServiceChargeAmount { get; private set; }

    public string? CustomerName { get; private set; }
    public string? CustomerPhone { get; private set; }
    public string? CustomerGstin { get; private set; }
    public string? CustomerLegalName { get; private set; }
    public string? CustomerStateCode { get; private set; }

    // Where the supply is made (GST state code); the restaurant's own state unless the cashier says otherwise.
    public string? PlaceOfSupply { get; private set; }

    // Fixed when the bill is finalized (its value no longer changes then); null before and on bills older than Phase 15.
    public GstSupplyType? SupplyType { get; private set; }
    public int? ClaimedByUserId { get; private set; }
    public Guid? ClaimedByDeviceId { get; private set; }
    public DateTime? ClaimedAt { get; private set; }
    public DateTime? ClaimExpiresAt { get; private set; }
    public DateTime? FinalizedAt { get; private set; }
    public DateTime? SettledAt { get; private set; }
    public int? SettledBy { get; private set; }
    public DateTime? VoidedAt { get; private set; }
    public string? VoidReason { get; private set; }
    public uint RowVersion { get; set; }

    public IReadOnlyCollection<BillItem> Items => _items;
    public IReadOnlyCollection<Payment> Payments => _payments;

    public decimal BalanceDue => Status is BillStatus.Open or BillStatus.Finalized ? Math.Max(0m, GrandTotal - PaidAmount) : 0m;

    public bool IsPending => Status is BillStatus.Open or BillStatus.Finalized;

    public bool IsHeldByOther(int userId, Guid? deviceId, DateTime nowUtc)
    {
        if (ClaimExpiresAt is null || ClaimExpiresAt <= nowUtc)
        {
            return false;
        }

        // A device is the counter; without one (tests, tools) the user is.
        return ClaimedByDeviceId is not null && deviceId is not null
            ? ClaimedByDeviceId != deviceId
            : ClaimedByUserId != userId;
    }

    public bool IsHeldBy(int userId, Guid? deviceId, DateTime nowUtc) =>
        ClaimExpiresAt > nowUtc && !IsHeldByOther(userId, deviceId, nowUtc);

    public void Claim(int userId, Guid? deviceId, DateTime nowUtc)
    {
        EnsurePending("claimed");
        ClaimedByUserId = userId;
        ClaimedByDeviceId = deviceId;
        ClaimedAt = IsHeldBy(userId, deviceId, nowUtc) ? ClaimedAt : nowUtc;
        ClaimExpiresAt = nowUtc.AddMinutes(BillingLimits.ClaimMinutes);
    }

    public void Release()
    {
        ClaimedByUserId = null;
        ClaimedByDeviceId = null;
        ClaimedAt = null;
        ClaimExpiresAt = null;
    }

    // Moves the chosen lines to a new bill for the same order (a guest or seat group paying on their own). The new bill
    // starts Open with the same customer and discount rules; a fixed-amount discount is shared by subtotal so the parts
    // add up to the original. Only an Open, unpaid bill can be split, and at least one line must stay behind.
    public Bill SplitOff(IReadOnlyCollection<int> billItemIds, int splitIndex, bool roundOff) =>
        SplitOff(billItemIds.Select(id => (id, (int?)null)).ToList(), splitIndex, roundOff);

    // Same, with a quantity per line (BIL-004): 2 of 3 naans move, 1 stays. A line moved whole needs no quantity. The part
    // keeps the line snapshot (price, tax rate, HSN, portion), so the parts add up to the original before rounding.
    public Bill SplitOff(IReadOnlyCollection<(int BillItemId, int? Quantity)> lines, int splitIndex, bool roundOff)
    {
        EnsureOpen("split");
        if (PaidAmount > 0)
        {
            throw new DomainException("Payments were already taken on this bill. It cannot be split.", ErrorCodes.InvalidStateTransition);
        }

        var ids = lines.Select(l => l.BillItemId).ToList();
        var chosen = _items.Where(i => ids.Contains(i.Id)).ToList();
        if (chosen.Count == 0 || chosen.Count != ids.Distinct().Count() || ids.Count != chosen.Count)
        {
            throw new DomainException("Choose the bill lines to move to the new bill.", ErrorCodes.ValidationError);
        }

        var partial = new List<(BillItem Line, int Quantity)>();
        var moving = new List<BillItem>();
        foreach (var (billItemId, quantity) in lines)
        {
            var line = chosen.First(i => i.Id == billItemId);
            if (quantity is null || quantity == line.Quantity)
            {
                moving.Add(line);
            }
            else if (quantity is { } q && q > 0 && q < line.Quantity)
            {
                partial.Add((line, q));
            }
            else
            {
                throw new DomainException($"Choose between 1 and {line.Quantity} of {line.DisplayName}.", ErrorCodes.ValidationError);
            }
        }

        if (moving.Count == _items.Count)
        {
            throw new DomainException("At least one line must stay on this bill.", ErrorCodes.ValidationError);
        }

        SplitOriginalGrandTotal ??= GrandTotal;
        var movedSubtotal = moving.Sum(i => i.LineSubtotal) + partial.Sum(p => p.Line.LineSubtotal * p.Quantity / p.Line.Quantity);
        var keptSubtotal = _items.Sum(i => i.LineSubtotal) - movedSubtotal;
        foreach (var (line, quantity) in partial)
        {
            moving.Add(line.SplitQuantity(quantity));
        }

        var sibling = new Bill
        {
            OrderId = OrderId,
            TableCode = TableCode,
            WaiterId = WaiterId,
            Status = BillStatus.Open,
            PaymentStatus = PaymentStatus.Pending,
            SplitIndex = splitIndex,
            SplitOriginalGrandTotal = SplitOriginalGrandTotal,
            SellerSnapshotJson = SellerSnapshotJson,
            CustomerName = CustomerName,
            CustomerPhone = CustomerPhone,
            CustomerGstin = CustomerGstin,
            CustomerLegalName = CustomerLegalName,
            CustomerStateCode = CustomerStateCode,
            PlaceOfSupply = PlaceOfSupply,
            SupplyType = SupplyType,
            DiscountId = DiscountId,
            DiscountType = DiscountType,
            DiscountValue = DiscountValue,
            DiscountReason = DiscountReason,
            DiscountApprovedBy = DiscountApprovedBy,
        };

        if (DiscountType == Contracts.Enums.DiscountType.FixedAmount && DiscountValue is { } fixedAmount && movedSubtotal + keptSubtotal > 0)
        {
            var share = decimal.Round(fixedAmount * movedSubtotal / (movedSubtotal + keptSubtotal), 2, MidpointRounding.AwayFromZero);
            sibling.DiscountValue = share;
            DiscountValue = fixedAmount - share;
        }

        _items.RemoveAll(i => moving.Contains(i));
        sibling._items.AddRange(moving);
        Recalculate(roundOff);
        sibling.Recalculate(roundOff);
        return sibling;
    }

    // Shown on the cashier's queue and the receipt: "T04 (B)" for the second part of table T04's bill.
    public void LabelPart(string baseTableCode, int splitIndex)
    {
        TableCode = $"{baseTableCode} ({BillParts.Letter(splitIndex)})";
    }

    public void ApplyDiscount(int? discountId, DiscountType type, decimal value, string? reason, int? approvedBy, bool roundOff)
    {
        EnsureOpen("discounted");
        Discount.CheckValue(type, value);
        if (type == Contracts.Enums.DiscountType.FixedAmount && value > Subtotal - ItemDiscountAmount)
        {
            throw new DomainException($"A fixed discount of {value:0.00} is more than the bill subtotal of {Subtotal - ItemDiscountAmount:0.00}.", ErrorCodes.ValidationError);
        }

        DiscountId = discountId;
        DiscountType = type;
        DiscountValue = value;
        DiscountReason = Clean(reason);
        DiscountApprovedBy = approvedBy;
        Recalculate(roundOff);
    }

    // A discount on one line (BD-13). Percentage or fixed amount off the line subtotal; value 0 removes it.
    public void SetItemDiscount(int billItemId, DiscountType type, decimal value, string? reason, bool roundOff, int? approvedBy = null)
    {
        EnsureOpen("discounted");
        var line = _items.FirstOrDefault(i => i.Id == billItemId)
            ?? throw new DomainException("That line is not on this bill.", ErrorCodes.NotFound);
        // Value 0 removes the line discount (the API accepts it and skips the approval for it); every other value is checked like a bill discount.
        if (value != 0)
        {
            Discount.CheckValue(type, value);
        }

        var amount = type == Contracts.Enums.DiscountType.Percentage
            ? BillCalculator.Money(line.LineGross * value / 100m)
            : value;
        if (amount > line.LineGross)
        {
            throw new DomainException($"A discount of {amount:0.00} is more than the line of {line.LineGross:0.00}.", ErrorCodes.ValidationError);
        }

        line.SetItemDiscount(amount, Clean(reason), approvedBy);
        Recalculate(roundOff);
    }

    public void StampSeller(string snapshotJson)
    {
        SellerSnapshotJson ??= snapshotJson;
    }

    public void ClearDiscount(bool roundOff)
    {
        EnsureOpen("changed");
        DiscountId = null;
        DiscountType = null;
        DiscountValue = null;
        DiscountReason = null;
        DiscountApprovedBy = null;
        Recalculate(roundOff);
    }

    public void SetCustomer(string? name, string? phone, string? gstin, string? legalName = null, string? stateCode = null, string? placeOfSupply = null)
    {
        // An invoice number is already issued once the bill is finalized: its customer and GST type are fixed then.
        if (Status != BillStatus.Open)
        {
            throw new DomainException(
                Status == BillStatus.Finalized
                    ? $"Invoice {InvoiceNumber} is already issued, so its customer cannot change. Reopen the bill first."
                    : $"Bill {BillNumber} is {Status} and its customer cannot be changed.",
                ErrorCodes.InvalidStateTransition);
        }

        var cleanGstin = Clean(gstin)?.ToUpperInvariant();
        if (cleanGstin is not null && Gstin.Validate(cleanGstin) is { } problem)
        {
            throw new DomainException(problem, ErrorCodes.ValidationError);
        }

        var state = Clean(stateCode) ?? (cleanGstin is null ? null : cleanGstin[..2]);
        var supplyState = Clean(placeOfSupply);
        foreach (var code in new[] { state, supplyState })
        {
            if (code is not null && !GstStates.IsKnown(code))
            {
                throw new DomainException($"{code} is not a GST state code.", ErrorCodes.ValidationError);
            }
        }

        CustomerName = Clean(name);
        CustomerPhone = Clean(phone);
        CustomerGstin = cleanGstin;
        CustomerLegalName = Clean(legalName);
        CustomerStateCode = state;
        PlaceOfSupply = supplyState;
    }

    public void ReassignWaiter(int waiterId)
    {
        if (IsPending && waiterId > 0)
        {
            WaiterId = waiterId;
        }
    }

    public void StampSeatingLabel(OrderType orderType, string? tableCode, string? billLetter, IEnumerable<int>? chairs, bool updateTableCode = false) =>
        Stamp(HotelPOS.Contracts.Floor.SeatingLabel.FromOrder(orderType, tableCode, billLetter, chairs), tableCode, updateTableCode);

    // Client UAT 2026-12-09 (merged tables): chairs named by table, so a bill of joined tables reads "Tables T05 + T06 - Bill A - Chairs
    // T05: 1,2,3,4; T06: 1,2,3,4,5,6" instead of six bare numbers that lose the second table.
    public void StampSeatingLabel(OrderType orderType, string? tableCode, string? billLetter, IReadOnlyCollection<HotelPOS.Contracts.Floor.ChairRef> chairs, bool updateTableCode = false) =>
        Stamp(HotelPOS.Contracts.Floor.SeatingLabel.FromOrder(orderType, tableCode, billLetter, chairs), tableCode, updateTableCode);

    private void Stamp(HotelPOS.Contracts.Floor.SeatingLabel label, string? tableCode, bool updateTableCode)
    {
        if (updateTableCode && !string.IsNullOrWhiteSpace(tableCode))
        {
            TableCode = tableCode;
        }

        if (label.IsEmpty)
        {
            BillLetter = null;
            ChairNumbersCsv = null;
            SeatingLabelSnapshot = null;
            return;
        }

        BillLetter = label.BillLetter;
        // The columns hold 64 and 100 characters: a very large joined party falls back to the plain numbers / a shortened header
        // rather than failing the bill.
        var stored = label.Chairs.Count > 0 ? label.StoredChairs : null;
        if (stored is { Length: > 64 })
        {
            stored = HotelPOS.Contracts.Floor.SeatingLabel.ChairsCsv(label.Chairs);
            stored = stored.Length <= 64 ? stored : stored[..stored.LastIndexOf(',', 63)];
        }

        ChairNumbersCsv = stored;
        var header = label.FormatHeader();
        SeatingLabelSnapshot = header.Length <= 100 ? header : header[..97] + "...";
    }

    // Decides the GSTR-1 table of this bill from its customer, place of supply and value. Called when the customer
    // changes and when the bill is finalized, so the stored type matches the final value.
    public void StampGst(string? restaurantState, decimal b2clThreshold)
    {
        PlaceOfSupply ??= restaurantState;
        var registered = CustomerGstin is not null && Gstin.IsValid(CustomerGstin);
        SupplyType = GstSupply.Classify(registered, GstSupply.IsInterState(restaurantState, PlaceOfSupply), GrandTotal, b2clThreshold);
    }

    public void Finalize(string invoiceNumber, int userId, DateTime nowUtc)
    {
        FinalizeWithoutNumber(userId, nowUtc);
        InvoiceNumber = invoiceNumber;
    }

    // Moves the bill to Finalized (and Settled when it is free) without an invoice number yet. The caller must call
    // AssignInvoiceNumber before the bill is saved, so the gap-free counter row is locked for the shortest time (PERF-001).
    public void FinalizeWithoutNumber(int userId, DateTime nowUtc)
    {
        EnsureOpen("finalized");
        Status = BillStatus.Finalized;
        FinalizedAt = nowUtc;
        if (GrandTotal == 0)
        {
            Settle(userId, nowUtc);
        }
    }

    public void AssignInvoiceNumber(string invoiceNumber)
    {
        if (Status is not (BillStatus.Finalized or BillStatus.Settled) || InvoiceNumber is not null)
        {
            throw new DomainException("An invoice number can only be given once, to a finalized bill.", ErrorCodes.InvalidStateTransition);
        }

        InvoiceNumber = invoiceNumber;
    }

    public Payment AddPayment(
        PaymentMethod method,
        decimal amount,
        decimal? tendered,
        string? reference,
        int userId,
        Guid? deviceId,
        Guid idempotencyKey,
        DateTime nowUtc)
    {
        if (Status == BillStatus.Open)
        {
            throw new DomainException("Finalize the bill before taking payment.", ErrorCodes.InvalidStateTransition);
        }

        EnsurePending("paid");
        if (!method.IsActive)
        {
            throw new DomainException($"Payment method {method.Name} is no longer active.");
        }

        if (amount <= 0 || decimal.Round(amount, 2) != amount)
        {
            throw new DomainException("Enter an amount above zero with at most two decimals.", ErrorCodes.ValidationError);
        }

        var cleanReference = Clean(reference);
        if (method.RequiresReference && cleanReference is null)
        {
            throw new DomainException($"Enter the {method.Name} reference number.", ErrorCodes.ValidationError);
        }

        var balance = BalanceDue;
        decimal applied;
        decimal? tenderedAmount = null;
        decimal? change = null;
        if (method.IsCash)
        {
            // A cash amount above the balance is only believable with the cash actually handed over: without it the change would
            // be a guess (a mistyped 99999 used to be taken as tendered 99999 and change 99474).
            if (tendered is null && amount > balance)
            {
                throw new DomainException(
                    $"The cash {amount:0.00} is more than the balance due of {balance:0.00}. Enter the cash received so the change can be shown.",
                    ErrorCodes.ValidationError);
            }

            tenderedAmount = tendered ?? amount;
            if (tenderedAmount < amount)
            {
                throw new DomainException("The cash tendered is less than the amount.", ErrorCodes.ValidationError);
            }

            applied = Math.Min(amount, balance);
            change = tenderedAmount - applied;
        }
        else
        {
            if (amount > balance)
            {
                throw new DomainException(
                    $"{method.Name} payment of {amount:0.00} is more than the balance due of {balance:0.00}.",
                    ErrorCodes.PaymentExceedsBalance);
            }

            applied = amount;
        }

        var payment = new Payment(method.Id, applied, tenderedAmount, change, cleanReference, userId, deviceId, idempotencyKey, nowUtc);
        _payments.Add(payment);
        if (method.Verification == PaymentVerification.Gateway && !method.IsCash)
        {
            // PAY-003: only a verified payment counts toward PaidAmount; this one waits for VerifyPayment.
            payment.MarkPending();
            return payment;
        }

        PaidAmount += applied;
        if (PaidAmount >= GrandTotal)
        {
            Settle(userId, nowUtc);
        }
        else
        {
            PaymentStatus = PaymentStatus.PartiallyPaid;
        }

        return payment;
    }

    public void Void(string reason, DateTime nowUtc)
    {
        if (Status != BillStatus.Finalized)
        {
            throw new DomainException(
                Status == BillStatus.Open
                    ? "Only a finalized bill can be voided. Reopen an open bill instead."
                    : $"Bill {BillNumber} is {Status} and cannot be voided.",
                ErrorCodes.InvalidStateTransition);
        }

        CancelUnpaid(reason, nowUtc);
    }

    public void Reopen(string reason, DateTime nowUtc)
    {
        EnsurePending("reopened");
        CancelUnpaid(reason, nowUtc);
    }

    // Takes a payment back off an invoice that is not yet paid in full (BIL-002, BD-16): money taken by mistake (wrong
    // method, wrong amount). A negative row is added, PaidAmount drops, and the invoice can be paid again, reopened or voided.
    // The original stays in the list as Refunded so reports still see both rows. A settled bill is refunded instead.
    public Payment ReversePayment(int paymentId, string reason, int userId, Guid? deviceId, Guid idempotencyKey, DateTime nowUtc)
    {
        if (Status != BillStatus.Finalized)
        {
            throw new DomainException(
                Status == BillStatus.Settled
                    ? "The bill is settled. Refund the payment instead."
                    : $"Bill {BillNumber} is {Status}; only a finalized invoice can have a payment reversed.",
                ErrorCodes.PaymentNotReversible);
        }

        var original = _payments.FirstOrDefault(p => p.Id == paymentId && !p.IsRefund)
            ?? throw new DomainException("That payment does not belong to this bill.", ErrorCodes.NotFound);
        var remaining = RefundableAmount(original);
        if (remaining <= 0)
        {
            throw new DomainException("That payment was already returned.", ErrorCodes.PaymentNotReversible);
        }

        var cleanReason = Clean(reason) ?? throw new DomainException("Enter the reason for the reversal.", ErrorCodes.ValidationError);
        var reversal = Payment.ReversalOf(original, remaining, cleanReason, userId, deviceId, idempotencyKey, nowUtc);
        _payments.Add(reversal);
        original.MarkRefunded();
        PaidAmount -= remaining;
        PaymentStatus = PaidAmount > 0 ? PaymentStatus.PartiallyPaid : PaymentStatus.Pending;
        return reversal;
    }

    // The payment can be reversed with ReversePayment (invoice Finalized, nothing returned of it yet).
    public bool CanReverse(Payment payment) => Status == BillStatus.Finalized && !payment.IsRefund && RefundableAmount(payment) > 0;

    public Payment Refund(int paymentId, decimal amount, string reason, int userId, Guid? deviceId, Guid idempotencyKey, DateTime nowUtc)
    {
        if (Status != BillStatus.Settled)
        {
            throw new DomainException("Only a settled bill can be refunded.", ErrorCodes.InvalidStateTransition);
        }

        var original = _payments.FirstOrDefault(p => p.Id == paymentId && !p.IsRefund)
            ?? throw new DomainException("That payment does not belong to this bill.", ErrorCodes.NotFound);
        var refundable = RefundableAmount(original);
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
        {
            throw new DomainException("Enter a refund amount above zero with at most two decimals.", ErrorCodes.ValidationError);
        }

        if (amount > refundable)
        {
            throw new DomainException($"At most {refundable:0.00} of this payment can still be refunded.");
        }

        var cleanReason = Clean(reason) ?? throw new DomainException("Enter the reason for the refund.", ErrorCodes.ValidationError);
        var refund = Payment.RefundOf(original, amount, cleanReason, userId, deviceId, idempotencyKey, nowUtc);
        _payments.Add(refund);
        RefundedAmount += amount;
        if (amount == refundable)
        {
            original.MarkRefunded();
        }

        if (RefundedAmount >= PaidAmount)
        {
            PaymentStatus = PaymentStatus.Refunded;
        }

        return refund;
    }

    // PAY-003: confirms (verified) or rejects a Pending gateway payment. Only now does the money count; a rejected one never does.
    public Payment VerifyPayment(int paymentId, bool verified, string? externalTxnId, int userId, DateTime nowUtc)
    {
        EnsurePending("verified");
        var payment = _payments.FirstOrDefault(p => p.Id == paymentId && !p.IsRefund)
            ?? throw new DomainException("That payment does not belong to this bill.", ErrorCodes.NotFound);
        if (!payment.IsPendingVerification)
        {
            throw new DomainException("That payment is not waiting for verification.", ErrorCodes.InvalidStateTransition);
        }

        var cleanTxn = Clean(externalTxnId);
        if (!verified)
        {
            payment.MarkVerificationFailed(cleanTxn);
            return payment;
        }

        if (payment.Amount > BalanceDue)
        {
            throw new DomainException(
                $"The payment of {payment.Amount:0.00} is more than the balance due of {BalanceDue:0.00}.",
                ErrorCodes.PaymentExceedsBalance);
        }

        payment.MarkVerified(cleanTxn);
        PaidAmount += payment.Amount;
        if (PaidAmount >= GrandTotal)
        {
            Settle(userId, nowUtc);
        }
        else
        {
            PaymentStatus = PaymentStatus.PartiallyPaid;
        }

        return payment;
    }

    public decimal RefundableAmount(Payment payment) =>
        payment.IsRefund || payment.VerificationStatus is PaymentVerificationStatus.Pending or PaymentVerificationStatus.Failed ? 0m : payment.Amount + _payments.Where(p => p.RefundOfPaymentId == payment.Id).Sum(p => p.Amount);

    private void Settle(int userId, DateTime nowUtc)
    {
        foreach (var pending in _payments.Where(p => p.IsPendingVerification))
        {
            pending.MarkVerificationFailed(null);
        }

        Status = BillStatus.Settled;
        PaymentStatus = PaymentStatus.Paid;
        SettledAt = nowUtc;
        SettledBy = userId;
        Release();
    }

    private void CancelUnpaid(string reason, DateTime nowUtc)
    {
        if (PaidAmount > 0)
        {
            throw new DomainException("Payments were already taken on this bill. Refund them instead.");
        }

        foreach (var pending in _payments.Where(p => p.IsPendingVerification))
        {
            pending.MarkVerificationFailed(null);
        }

        Status = BillStatus.Voided;
        PaymentStatus = PaymentStatus.Cancelled;
        VoidedAt = nowUtc;
        VoidReason = Clean(reason);
        Release();
    }

    private void Recalculate(bool roundOff)
    {
        var discount = DiscountType is { } type && DiscountValue is { } value ? new BillDiscountInput(type, value) : null;
        var result = BillCalculator.Calculate(_items.Select(i => i.ToInput()).ToList(), discount, roundOff);
        for (var i = 0; i < _items.Count; i++)
        {
            _items[i].Apply(result.Lines[i]);
        }

        Subtotal = result.Subtotal;
        DiscountAmount = result.DiscountAmount;
        TaxableAmount = result.TaxableAmount;
        TaxAmount = result.TaxAmount;
        RoundOff = result.RoundOff;
        GrandTotal = result.GrandTotal;
    }

    private void EnsureOpen(string action)
    {
        if (Status != BillStatus.Open)
        {
            throw new DomainException(
                Status == BillStatus.Finalized
                    ? $"Bill {BillNumber} is finalized and cannot be {action}. Reopen it first."
                    : $"Bill {BillNumber} is {Status} and cannot be {action}.",
                ErrorCodes.InvalidStateTransition);
        }
    }

    private void EnsurePending(string action)
    {
        if (!IsPending)
        {
            throw new DomainException($"Bill {BillNumber} is {Status} and cannot be {action}.", ErrorCodes.InvalidStateTransition);
        }
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public sealed class BillItem
{
    private BillItem()
    {
    }

    internal BillItem(BillLineInput line)
    {
        OrderItemId = line.OrderItemId;
        ItemName = line.ItemName;
        Quantity = line.Quantity;
        UnitPrice = line.UnitPrice;
        ModifiersAmount = line.ModifiersAmount;
        TaxRatePercent = line.TaxRatePercent;
        SeatCode = line.SeatCode;
        PortionName = line.PortionName;
        PortionQuantity = line.PortionQuantity;
        PortionUnit = line.PortionUnit;
        IsParcel = line.IsParcel;
        PackagingCharge = line.PackagingCharge;
        PackagingPerLine = line.PackagingPerLine;
        ModifiersSummary = line.ModifiersSummary;
        HsnSac = line.HsnSac;
        ItemDiscountAmount = line.ItemDiscountAmount;
        ItemDiscountReason = line.ItemDiscountReason;
    }

    internal void SetItemDiscount(decimal amount, string? reason, int? approvedBy = null)
    {
        ItemDiscountAmount = amount;
        ItemDiscountReason = amount > 0 ? reason : null;
        ItemDiscountApprovedBy = amount > 0 ? approvedBy : null;
    }

    // Moves `quantity` units to a new line with the same snapshot; this line keeps the rest. A line discount follows the units.
    // A once-per-line packaging charge is not split: it stays on this line, and the moved units carry none (still marked parcel).
    internal BillItem SplitQuantity(int quantity)
    {
        var moved = new BillItem
        {
            OrderItemId = OrderItemId,
            ItemName = ItemName,
            Quantity = quantity,
            UnitPrice = UnitPrice,
            ModifiersAmount = ModifiersAmount,
            TaxRatePercent = TaxRatePercent,
            SeatCode = SeatCode,
            PortionName = PortionName,
            PortionQuantity = PortionQuantity,
            PortionUnit = PortionUnit,
            IsParcel = IsParcel,
            PackagingCharge = PackagingPerLine ? 0m : PackagingCharge,
            PackagingPerLine = PackagingPerLine,
            ModifiersSummary = ModifiersSummary,
            HsnSac = HsnSac,
            ItemDiscountReason = ItemDiscountReason,
            ItemDiscountApprovedBy = ItemDiscountApprovedBy,
            ItemDiscountAmount = BillCalculator.Money(ItemDiscountAmount * quantity / Quantity),
        };
        ItemDiscountAmount -= moved.ItemDiscountAmount;
        Quantity -= quantity;
        return moved;
    }

    public int Id { get; private set; }
    public int BillId { get; private set; }

    // Copied from the order line: the portion sold ("Half"); null for an item with a single price.
    public string? PortionName { get; private set; }
    public decimal? PortionQuantity { get; private set; }
    public string? PortionUnit { get; private set; }
    public bool IsParcel { get; private set; }
    public decimal PackagingCharge { get; private set; }

    // Copied from the order line: true = PackagingCharge is charged once on the line and UnitPrice excludes it; false = an
    // older line whose UnitPrice already holds the packaging per unit.
    public bool PackagingPerLine { get; private set; }

    public decimal LinePackaging => PackagingPerLine ? PackagingCharge : 0m;

    // All the packaging this line pays, for the "parcel charges" figure.
    public decimal ParcelChargeTotal => PackagingPerLine ? PackagingCharge : PackagingCharge * Quantity;

    public string? ModifiersSummary { get; private set; }

    // HSN/SAC of the menu item when the bill was requested (BIL-007, RPT-006); null on older bills.
    public string? HsnSac { get; private set; }

    // Discount on this line alone, taken before the bill discount (BD-13, BIL-005).
    public decimal ItemDiscountAmount { get; private set; }
    public string? ItemDiscountReason { get; private set; }

    // Phase 49: the manager who approved a line discount above the cashier cap (null when none was needed).
    public int? ItemDiscountApprovedBy { get; private set; }

    // Price of the line before any discount; the base a line discount is taken from.
    public decimal LineGross => BillCalculator.Money(((UnitPrice + ModifiersAmount) * Quantity) + LinePackaging);

    public string DisplayName => HotelPOS.Contracts.Menu.ItemDisplayName.Compose(ItemName, PortionName);

    // Copied from the order line: the seat the dish was ordered for ("4A"), null for the whole table.
    public string? SeatCode { get; private set; }
    public int OrderItemId { get; private set; }
    public string ItemName { get; private set; } = string.Empty;
    public int Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }

    // Sum of the modifier price deltas for one unit.
    public decimal ModifiersAmount { get; private set; }

    public decimal LineSubtotal { get; private set; }
    public decimal DiscountShare { get; private set; }
    public decimal TaxRatePercent { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal LineTotal { get; private set; }

    internal BillLineInput ToInput() => new(
        OrderItemId,
        ItemName,
        Quantity,
        UnitPrice,
        ModifiersAmount,
        TaxRatePercent,
        false,
        SeatCode,
        PortionName,
        PortionQuantity,
        PortionUnit,
        IsParcel,
        PackagingCharge,
        ModifiersSummary,
        HsnSac,
        ItemDiscountAmount,
        ItemDiscountReason,
        PackagingPerLine);

    internal void Apply(BillLineResult result)
    {
        LineSubtotal = result.LineSubtotal;
        DiscountShare = result.DiscountShare;
        TaxAmount = result.TaxAmount;
        LineTotal = result.LineTotal;
    }
}

public sealed class Payment : BaseEntity
{
    private Payment()
    {
    }

    internal Payment(
        int paymentMethodId,
        decimal amount,
        decimal? tenderedAmount,
        decimal? changeAmount,
        string? reference,
        int receivedBy,
        Guid? deviceId,
        Guid idempotencyKey,
        DateTime paidAtUtc)
    {
        PaymentMethodId = paymentMethodId;
        Amount = amount;
        TenderedAmount = tenderedAmount;
        ChangeAmount = changeAmount;
        Reference = reference;
        Status = PaymentRecordStatus.Completed;
        ReceivedBy = receivedBy;
        DeviceId = deviceId;
        IdempotencyKey = idempotencyKey;
        PaidAt = paidAtUtc;
    }

    public int BillId { get; private set; }
    public int PaymentMethodId { get; private set; }

    // Refund rows carry a negative amount and point at the payment they return.
    public decimal Amount { get; private set; }

    public decimal? TenderedAmount { get; private set; }
    public decimal? ChangeAmount { get; private set; }
    public string? Reference { get; private set; }
    public PaymentRecordStatus Status { get; private set; }
    public int ReceivedBy { get; private set; }
    public Guid? DeviceId { get; private set; }
    public DateTime PaidAt { get; private set; }
    public Guid IdempotencyKey { get; private set; }
    public int? RefundOfPaymentId { get; private set; }
    public string? RefundReason { get; private set; }

    // The cash shift whose drawer took (or paid back) this cash; null for card, UPI and payments before Phase 13.
    public int? CashShiftId { get; private set; }

    // PAY-004: how the receipt ended. Printed or Failed is reported by the terminal that printed; a reprint never changes the payment itself.
    public ReceiptPrintStatus ReceiptPrintStatus { get; private set; }

    public void RecordReceiptPrint(ReceiptPrintStatus status) => ReceiptPrintStatus = status;

    public bool IsRefund => RefundOfPaymentId is not null;

    public void RecordInShift(int cashShiftId)
    {
        if (CashShiftId is not null && CashShiftId != cashShiftId)
        {
            throw new DomainException("This payment already belongs to another cash shift.");
        }

        CashShiftId = cashShiftId;
    }

    // Phase 10 (BIL-002): a reversal of a payment on an invoice not yet paid in full. Counts as money returned in reports
    // (a negative payment row) but never as a refund of a sale.
    public bool IsReversal { get; private set; }

    // Phase 49 (PAY-003): a Gateway method's payment waits as Pending (Status Voided, so no total counts it) until VerifyPayment confirms it.
    public PaymentVerificationStatus VerificationStatus { get; private set; }

    // The gateway or terminal transaction id, set when the payment is verified or rejected.
    public string? ExternalTxnId { get; private set; }

    public bool IsPendingVerification => VerificationStatus == PaymentVerificationStatus.Pending;

    internal void MarkPending()
    {
        VerificationStatus = PaymentVerificationStatus.Pending;
        Status = PaymentRecordStatus.Voided;
    }

    internal void MarkVerified(string? externalTxnId)
    {
        VerificationStatus = PaymentVerificationStatus.Verified;
        ExternalTxnId = externalTxnId;
        Status = PaymentRecordStatus.Completed;
    }

    internal void MarkVerificationFailed(string? externalTxnId)
    {
        VerificationStatus = PaymentVerificationStatus.Failed;
        ExternalTxnId = externalTxnId;
        Status = PaymentRecordStatus.Voided;
    }

    internal static Payment ReversalOf(Payment original, decimal amount, string reason, int userId, Guid? deviceId, Guid idempotencyKey, DateTime nowUtc)
    {
        var reversal = RefundOf(original, amount, reason, userId, deviceId, idempotencyKey, nowUtc);
        reversal.IsReversal = true;
        return reversal;
    }

    internal static Payment RefundOf(Payment original, decimal amount, string reason, int userId, Guid? deviceId, Guid idempotencyKey, DateTime nowUtc) =>
        new(original.PaymentMethodId, -amount, null, null, original.Reference, userId, deviceId, idempotencyKey, nowUtc)
        {
            RefundOfPaymentId = original.Id,
            RefundReason = reason,
        };

    internal void MarkRefunded() => Status = PaymentRecordStatus.Refunded;
}
