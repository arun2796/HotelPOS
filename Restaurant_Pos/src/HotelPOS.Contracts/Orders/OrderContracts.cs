using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Orders;

public static class OrderLimits
{
    public const int MaxQuantity = 99;
    public const int MaxItemsPerRequest = 100;
    public const int NotesMaxLength = 500;
    public const int ReasonMaxLength = 300;
    public const int CustomerNameMaxLength = 200;
    public const int CustomerPhoneMaxLength = 20;
    public const int DeliveryAddressMaxLength = 500;
}

public sealed record OrderItemInput
{
    public int MenuItemId { get; init; }
    public int Quantity { get; init; } = 1;
    public string? Notes { get; init; }
    public IReadOnlyList<int> ModifierOptionIds { get; init; } = Array.Empty<int>();

    // Takeaway packed with a dine-in meal: the item's packaging charge is added and the KOT is marked "Parcel".
    public bool IsParcel { get; init; }

    // Per-item order type ("dine_in" or "parcel"): when supplied, overrides IsParcel cleanly.
    [System.Text.Json.Serialization.JsonPropertyName("order_type")]
    public string? OrderType { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool EffectiveIsParcel =>
        string.Equals(OrderType, "parcel", StringComparison.OrdinalIgnoreCase)
        || (!string.Equals(OrderType, "dine_in", StringComparison.OrdinalIgnoreCase) && IsParcel);

    // "4A": the seat the dish is for (table code + letter, limited by the table's capacity). Null = whole table.
    public string? SeatCode { get; init; }

    // HPOS-F007: optional specific ChairId for per-chair split/billing.
    public int? ChairId { get; init; }

    // Client UAT 2026-12-10: the chairs the dish is served to, one or several (physical chair ids, so T01-C1 and T02-C1 differ). Empty = the
    // whole party (or ChairId alone, from an older app). Quantity is NOT multiplied by the chair count: Dosa x2 for chairs 1 and 3 is two Dosas.
    public IReadOnlyList<int> ServingChairIds { get; init; } = Array.Empty<int>();

    // Joined tables (MT5): the table of the group the dish is served at. Null = the whole party; one KOT either way.
    public int? ServingTableId { get; init; }

    // The portion ordered (Quarter, Half...). Null on an item with a single portion on sale means that portion; on an item with
    // two or more portions on sale it is refused, so an older app can never charge the wrong one by default.
    public int? PortionId { get; init; }
}

public sealed record CreateOrderRequest
{
    public OrderType OrderType { get; init; } = OrderType.DineIn;
    public int? TableId { get; init; }
    public string? BillLetter { get; init; }
    public int GuestCount { get; init; }
    public string? Notes { get; init; }
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? DeliveryAddress { get; init; }
    public string? DeliveryNotes { get; init; }
    public IReadOnlyList<OrderItemInput> Items { get; init; } = Array.Empty<OrderItemInput>();
    public IReadOnlyList<int> ChairIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();

    // Chairs named by table (T02-C1) for a party on several joined tables (MT4); bare ChairNumbers mean the order table.
    public IReadOnlyList<Floor.ChairRef> ChairRefs { get; init; } = Array.Empty<Floor.ChairRef>();

    // Set by the seating flow (SeatParty): the booking whose reserved chairs this group may take (FLR-017).
    public int? ReservationId { get; init; }
    public bool Submit { get; init; }
}

public sealed record ReplaceOrderItemsRequest
{
    public IReadOnlyList<OrderItemInput> Items { get; init; } = Array.Empty<OrderItemInput>();
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record AppendOrderItemsRequest
{
    public IReadOnlyList<OrderItemInput> Items { get; init; } = Array.Empty<OrderItemInput>();
}

// What an append that could not be applied (409) says about the order as it is now, so the client keeps its cart and can
// "Review & resend" (ORD-010). OrderRowVersion is the order's version right now; CurrentItemsCount the lines on it that are not cancelled.
public sealed record AppendConflictDto
{
    public string OrderRowVersion { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public int CurrentItemsCount { get; init; }
}

// Values of AppendConflictDto.Reason.
public static class AppendConflictReasons
{
    // Another terminal changed the order at the same moment; nothing was added.
    public const string Changed = "changed";
    // Another user has the order open for editing.
    public const string Locked = "locked";
    // The bill was requested: withdraw it first (AO3).
    public const string BillRequested = "bill_requested";
    // The invoice is finalized: a manager must reopen the bill first (AO3).
    public const string InvoiceFinalized = "invoice_finalized";
    // The order is paid or part paid: add a supplemental order (AO3).
    public const string Paid = "paid";
    // The order is cancelled or otherwise closed.
    public const string Closed = "closed";
}

// Takes a bill request back so items can be added to the order again (AO3). RowVersion is the order's version as the screen saw it.
public sealed record WithdrawBillRequest
{
    public string Reason { get; init; } = string.Empty;
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record UpdateOrderRequest
{
    public int GuestCount { get; init; }
    public string? Notes { get; init; }
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? DeliveryAddress { get; init; }
    public string? DeliveryNotes { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record CancelOrderRequest
{
    public string? Reason { get; init; }
    public Billing.ManagerApprovalDto? Approval { get; init; }

    // STK-001: null = by kitchen progress per dish; Restock never puts back dishes the kitchen has started; Waste writes all off.
    public Enums.StockDisposition? Disposition { get; init; }
}

public sealed record OrderQuery : PagedQuery
{
    public OrderType? OrderType { get; init; }
    public OrderStatus? Status { get; init; }
    public int? TableId { get; init; }
    public int? WaiterId { get; init; }
    public bool? Mine { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }

    // Client UAT 2026-12-09: Active or History (see OrderListScope); null lists every order.
    public OrderListScope? Scope { get; init; }

    // Order number, customer name or phone, or table code (contains, case-insensitive).
    public string? Search { get; init; }
}

public sealed record OrderSummaryDto
{
    public int Id { get; init; }
    public int OrderNumber { get; init; }
    // The paid order this one adds to (a supplemental order, AO3); null for an ordinary order.
    public int? ParentOrderId { get; init; }
    public OrderType OrderType { get; init; }
    public int? TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();

    // Client UAT 2026-12-16: the same chairs named by their own table, so a joined party's card reads "Tables T03 + T11 - Bill A - ..."
    // and never folds T03-C1 and T11-C1 into one "Chairs 1".
    public IReadOnlyList<Floor.ChairRef> ChairRefs { get; init; } = Array.Empty<Floor.ChairRef>();
    public string? SeatingLabel { get; init; }
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public int WaiterId { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public int GuestCount { get; init; }
    public OrderStatus Status { get; init; }
    public int ItemCount { get; init; }
    public decimal ApproxTotal { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? SubmittedAtUtc { get; init; }
    public DateTime? ClosedAtUtc { get; init; }

    // Client UAT 2026-12-09: derived on the server from the kitchen tickets and the bills (OrderProgress), never from Status alone.
    public KitchenOrderStatus? KitchenStatus { get; init; }
    public int TicketCount { get; init; }
    public int OpenTicketCount { get; init; }
    public int ReadyTicketCount { get; init; }
    public OrderFulfillmentState FulfillmentState { get; init; }
    public OrderPaymentState PaymentState { get; init; } = OrderPaymentState.Unpaid;

    // The bills (not voided): their grand total once a bill exists (null before), what was paid, and what is still owed.
    public decimal? BillTotal { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal BalanceDue { get; init; }

    // What the guest pays: the bill once there is one, the items' estimate before.
    public decimal DisplayTotal => BillTotal ?? ApproxTotal;
}

public sealed record OrderDetailDto
{
    public int Id { get; init; }
    public int OrderNumber { get; init; }
    // The paid order this one adds to (a supplemental order, AO3); null for an ordinary order. Its number is for display.
    public int? ParentOrderId { get; init; }
    public int? ParentOrderNumber { get; init; }
    public OrderType OrderType { get; init; }
    public int? TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? SeatingLabel { get; init; }
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? DeliveryAddress { get; init; }
    public string? DeliveryNotes { get; init; }
    public int WaiterId { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public int GuestCount { get; init; }
    public string? Notes { get; init; }
    public OrderStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? SubmittedAtUtc { get; init; }
    public DateTime? CancelledAtUtc { get; init; }
    public string? CancelReason { get; init; }
    public IReadOnlyList<OrderItemDto> Items { get; init; } = Array.Empty<OrderItemDto>();
    public IReadOnlyList<OrderTicketDto> Tickets { get; init; } = Array.Empty<OrderTicketDto>();
    public IReadOnlyList<SeatGroupStatusDto> SeatGroups { get; init; } = Array.Empty<SeatGroupStatusDto>();
    public OrderBillDto? Bill { get; init; }

    public decimal ApproxSubtotal { get; init; }

    public bool CanModify { get; init; }
    public IReadOnlyList<Floor.OrderChairDto> Chairs { get; init; } = Array.Empty<Floor.OrderChairDto>();

    // The chairs of the order named by their table ("T01-C1", "T02-C6"): numbers alone are ambiguous once the order sits on joined tables.
    public IReadOnlyList<string> ChairLabels { get; init; } = Array.Empty<string>();
    public string? LockedByWaiterName { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record OrderItemDto
{
    public int Id { get; init; }
    public int BatchNumber { get; init; }
    public int MenuItemId { get; init; }
    public string ItemName { get; init; } = string.Empty;

    // The portion sold, frozen with the line; null for an item with a single price. DisplayName is what staff read:
    // "Chicken Biryani (Half)", "Chicken Biryani (Half) (Parcel)".
    public int? PortionId { get; init; }
    public string? PortionName { get; init; }
    public decimal? PortionQuantity { get; init; }
    public string? PortionUnit { get; init; }

    // Never blank: without a server-filled value (older server, hand-built line) it falls back to name + portion.
    public string DisplayName
    {
        get => string.IsNullOrWhiteSpace(_displayName) ? Menu.ItemDisplayName.Compose(ItemName, PortionName) : _displayName;
        init => _displayName = value;
    }

    private readonly string _displayName = string.Empty;
    public decimal UnitPrice { get; init; }
    public int Quantity { get; init; }
    public string? Notes { get; init; }
    public decimal TaxRatePercent { get; init; }
    public int PreparationStationId { get; init; }
    public OrderItemStatus Status { get; init; }
    public bool IsParcel { get; init; }
    public decimal PackagingCharge { get; init; }

    // True: PackagingCharge is charged once on the line and UnitPrice is the food price alone. False (older lines): UnitPrice already holds the packaging per unit.
    public bool PackagingPerLine { get; init; }
    public string? SeatCode { get; init; }
    public int? ChairId { get; init; }
    public int? ChairNumber { get; init; }

    // Client UAT 2026-12-10: the chairs the dish is served to and their label as frozen when ordered ("T01-C1, T01-C3"); empty = whole party.
    public IReadOnlyList<int> ServingChairIds { get; init; } = Array.Empty<int>();
    public string? ServingChairsLabel { get; init; }
    public int? ServingTableId { get; init; }
    public string? ServingTableCode { get; init; }
    public IReadOnlyList<OrderItemModifierDto> Modifiers { get; init; } = Array.Empty<OrderItemModifierDto>();
    public decimal LineTotal { get; init; }
    public int? TicketId { get; init; }
    public KitchenOrderStatus? TicketStatus { get; init; }
}

public sealed record OrderTicketDto
{
    public int Id { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int BatchNumber { get; init; }
    public string StationCode { get; init; } = string.Empty;
    public KitchenOrderStatus Status { get; init; }

    // The seat group this ticket is for; empty for the whole table. Each seat group has tickets of its own.
    public string? SeatCode { get; init; }
}

// Where one seat group of the order stands in the kitchen: its dishes only, never another group's.
public sealed record SeatGroupStatusDto
{
    public string SeatCode { get; init; } = string.Empty;
    public int ItemCount { get; init; }
    public int Quantity { get; init; }

    // The least advanced of the group's open tickets; null while nothing of it has been sent, or all was cancelled.
    public KitchenOrderStatus? KitchenStatus { get; init; }
}

public sealed record OrderItemModifierDto(int ModifierOptionId, string Name, decimal PriceDelta);

public sealed record TransferOrderRequest
{
    public int WaiterId { get; init; }
    public string RowVersion { get; init; } = string.Empty;
}

// Putting active orders together (Phase 5, FLR-007, MT7). RowVersions: the version of the target and of every source as the screen saw them.
public sealed record ConsolidateOrdersRequest
{
    public int TargetOrderId { get; init; }
    public IReadOnlyList<int> SourceOrderIds { get; init; } = Array.Empty<int>();
    public IReadOnlyDictionary<int, string> RowVersions { get; init; } = new Dictionary<int, string>();
    public string Reason { get; init; } = string.Empty;
}

public sealed record ConsolidationSourceDto
{
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public OrderStatus Status { get; init; }
    public int GuestCount { get; init; }
    public int ItemCount { get; init; }
    public decimal ApproxSubtotal { get; init; }
}

public sealed record ConsolidationTicketDto
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int FromOrderId { get; init; }
    public KitchenOrderStatus Status { get; init; }
}

// What combining would do, read-only. CanConsolidate false: BlockedReason says why (a draft, a paid or billed order...).
public sealed record ConsolidationPreviewDto
{
    public int TargetOrderId { get; init; }
    public int TargetOrderNumber { get; init; }
    public string TargetTableCode { get; init; } = string.Empty;
    public IReadOnlyList<ConsolidationSourceDto> Sources { get; init; } = Array.Empty<ConsolidationSourceDto>();
    public int LinesMoved { get; init; }
    public int QuantityMoved { get; init; }
    public IReadOnlyList<ConsolidationTicketDto> Tickets { get; init; } = Array.Empty<ConsolidationTicketDto>();
    public int OpenBillsAffected { get; init; }
    public int GuestsAfter { get; init; }
    public decimal ApproxSubtotalAfter { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public bool CanConsolidate { get; init; }
    public string? BlockedReason { get; init; }
    public IReadOnlyDictionary<int, string> RowVersions { get; init; } = new Dictionary<int, string>();
}

// UAT-03: the customer of a delivery order that already exists, changed from the order screen ("Edit details"). Adding items never sends it.
public sealed record UpdateDeliveryDetailsRequest
{
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? DeliveryAddress { get; init; }
    public string? DeliveryNotes { get; init; }
}
