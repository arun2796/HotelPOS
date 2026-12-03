namespace HotelPOS.Contracts.Security;

// Phase 12 (SEC-008, RL6): what the signed-in user may do with ONE order or bill right now, computed by the server from the same facts
// the commands check (permission, ownership, the order edit lock, the bill claim, the state). Clients render their buttons from
// Actions instead of recomputing the rules; the server still refuses a command that is not allowed.
// GET api/orders/{id}/capabilities and GET api/bills/{id}/capabilities. Strings are append-only.
public sealed record CapabilitiesDto
{
    public string EntityType { get; init; } = string.Empty;
    public int EntityId { get; init; }
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();

    public bool Has(string action) => Actions.Contains(action, StringComparer.Ordinal);
}

public static class OrderActions
{
    public const string AddItems = "order.add-items";
    public const string Cancel = "order.cancel";
    public const string CancelItem = "order.cancel-item";
    public const string AmendItem = "order.amend-item";
    public const string Combine = "order.combine";
    public const string ReleaseChair = "order.release-chair";
    public const string Serve = "order.serve";
    public const string RequestBill = "order.request-bill";
    public const string WithdrawBill = "order.withdraw-bill";
    public const string AddSupplemental = "order.add-supplemental";
    public const string MarkDeparted = "order.mark-departed";
}

public static class BillActions
{
    public const string Claim = "bill.claim";
    public const string Release = "bill.release";
    public const string Discount = "bill.discount";
    public const string Customer = "bill.customer";
    public const string Finalize = "bill.finalize";
    public const string Pay = "bill.pay";
    public const string Close = "bill.close";
    public const string Split = "bill.split";
    public const string Print = "bill.print";

    // The caller holds the permission themselves.
    public const string Void = "bill.void";
    public const string Reopen = "bill.reopen";
    public const string Refund = "bill.refund";
    public const string ReversePayment = "bill.reverse-payment";

    // The caller may start the action but a manager must approve it (suffix on the action above).
    public const string ApprovalSuffix = ".approval";
}
