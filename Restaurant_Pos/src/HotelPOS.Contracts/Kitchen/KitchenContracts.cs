using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Kitchen;

public sealed record KitchenTicketDto
{
    public int Id { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public int BatchNumber { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public OrderType OrderType { get; init; } = OrderType.DineIn;
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public string? DeliveryAddress { get; init; }

    // FPG-KITCHEN: the order-level cooking note ("no_ice") the waiter typed in the review sheet; shown on the board and the KOT with every ticket of the order.
    public string? OrderNotes { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public int StationId { get; init; }
    public string StationCode { get; init; } = string.Empty;

    // The seat group the ticket is for ("T01A+B"); empty for the whole table. A ticket never mixes seat groups.
    public string? SeatCode { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? KotHeader { get; init; }

    // Phase 8 (KT2, KIT-008, KIT-010). BillLetter: the bill the order belongs to ("A"). ChairsLabel / WaiterName / TableCode are the
    // header the ticket was created with; NowAtTableCode is set only when the order has since moved to another table.
    public string? BillLetter { get; init; }
    public string? ChairsLabel { get; init; }
    public string? NowAtTableCode { get; init; }

    // Client UAT 2026-12-10: where this ticket's dishes are served ("T01-C1", "T01-C1, T01-C3"), "Whole party", or "Per dish" when its lines
    // go to different chairs (each line then names its own). Null when no dish carries serving chairs (older tickets). ChairsLabel stays the
    // party's chairs: context, never the destination.
    public string? ServingLabel { get; init; }

    // Started to Ready, in seconds; null until the ticket is Ready.
    public int? PrepSeconds { get; init; }

    // New or Preparing for longer than Kitchen.DelayMinutes.
    public bool IsDelayed { get; init; }

    // How many amendments (CANCEL / AMEND slips) this ticket has had after it was sent.
    public int AmendmentCount { get; init; }

    // Phase 49 (KIT-003/004/005/006): who took the food and how, the recalls, and the amendment history (CANCEL/AMEND slips) of the ticket.
    // PickupKind says how it left the pass; CompletedByName is the user who completed it; CollectedBy is the free-text name given at a counter handover.
    public string? CompletedByName { get; init; }
    public string? CollectedBy { get; init; }
    public int RecallCount { get; init; }
    public string? LastRecallReason { get; init; }
    public IReadOnlyList<KitchenAmendmentDto> Amendments { get; init; } = Array.Empty<KitchenAmendmentDto>();
    public KitchenOrderStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? AcceptedAtUtc { get; init; }
    public DateTime? StartedAtUtc { get; init; }
    public DateTime? ReadyAtUtc { get; init; }
    public DateTime? CompletedAtUtc { get; init; }
    public PickupKind? PickupKind { get; init; }
    public DateTime? CancelledAtUtc { get; init; }
    public IReadOnlyList<KitchenTicketItemDto> Items { get; init; } = Array.Empty<KitchenTicketItemDto>();
    public string RowVersion { get; init; } = string.Empty;
}

public sealed record KitchenTicketItemDto
{
    public int OrderItemId { get; init; }
    // The dish as staff read it: "Chicken Biryani (Half)" (the portion is part of the name, so every kitchen view shows it).
    public string Name { get; init; } = string.Empty;

    // The portion on its own, for views that style it separately; null for an item with a single price.
    public string? PortionName { get; init; }
    public decimal? PortionQuantity { get; init; }
    public string? PortionUnit { get; init; }
    public int Quantity { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<string> Modifiers { get; init; } = Array.Empty<string>();
    public bool IsCancelled { get; init; }

    public bool IsParcel { get; init; }

    // The seat the dish is for ("4A"); also written at the front of Notes so every ticket view shows it.
    public string? SeatCode { get; init; }

    // Joined tables (MT5): the table the dish is served at ("T02"); null when the party is on one table or the dish is for everyone.
    public string? ServingTableCode { get; init; }

    // Client UAT 2026-12-10: the chairs this dish is served to ("T01-C1, T01-C3"); null = the whole party.
    public string? ServingLabel { get; init; }

    // The menu item's picture URL (same scheme as MenuItemDto.ImageUrl); null when the item has none.
    public string? ImageUrl { get; init; }
}

public sealed record KitchenTicketListDto
{
    public IReadOnlyList<KitchenTicketDto> Tickets { get; init; } = Array.Empty<KitchenTicketDto>();
    public DateTime ServerTimeUtc { get; init; }
}

public sealed record KitchenTicketQuery
{
    public int? StationId { get; init; }
    public KitchenOrderStatus? Status { get; init; }
}

public sealed record CancelOrderItemRequest
{
    public string? Reason { get; init; }
    public Billing.ManagerApprovalDto? Approval { get; init; }

    // STK-002: what happens to the portions. Null = by kitchen progress (not started: back on the count; started: written off).
    // Restock only applies to a dish the kitchen had not started.
    public Enums.StockDisposition? Disposition { get; init; }
}

// Phase 8. Counter handover of takeaway/delivery food (BD-05, KIT-004).
public sealed record HandoverRequest
{
    public string? CollectedBy { get; init; }
}

// KIT-005: a recall needs a reason; a manager approval is added when the setting Kitchen.RecallNeedsApproval is on.
public sealed record RecallRequest
{
    // Used when a pre-Phase-8 client posts a recall without a body.
    public const string LegacyReason = "Recalled from the kitchen screen (no reason entered)";

    public string Reason { get; init; } = string.Empty;
    public Billing.ManagerApprovalDto? Approval { get; init; }
}

// KIT-003: the waiter picks up the listed ready tickets of the order; null or empty keeps the old "every ready ticket".
public sealed record ServeOrderRequest
{
    public IReadOnlyList<int>? TicketIds { get; init; }
}

// ORD-007 / KIT-006: change a line that is already with the kitchen. Cancel takes the whole line; QtyReduce takes NewQuantity
// (smaller, at least 1); NoteFix takes NewNote; ModifierFix takes RemoveModifierIds (extra options cannot be added after the KOT, send a new item).
public sealed record AmendItemRequest
{
    public AmendKind Kind { get; init; }
    public int? NewQuantity { get; init; }
    public string? NewNote { get; init; }
    public IReadOnlyList<int>? RemoveModifierIds { get; init; }
    public string? Reason { get; init; }
    public Billing.ManagerApprovalDto? Approval { get; init; }

    // STK-001: Cancel / QtyReduce only. null = by kitchen progress (unstarted goes back on the count, started is written off); Waste writes the
    // removed portion off; Restock never puts a dish the kitchen has started back. Ignored for NoteFix / ModifierFix.
    public Enums.StockDisposition? Disposition { get; init; }
}

public sealed record KitchenAmendmentDto
{
    public int Id { get; init; }
    public int VoidTicketId { get; init; }
    public string SlipNumber { get; init; } = string.Empty;
    public int KitchenOrderId { get; init; }
    public int OrderItemId { get; init; }
    public AmendKind Kind { get; init; }
    public string ItemName { get; init; } = string.Empty;
    public int OldQuantity { get; init; }
    public int NewQuantity { get; init; }
    public string? OldNote { get; init; }
    public string? NewNote { get; init; }
    public string? Reason { get; init; }
    public bool WasteRecorded { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

// Phase 49 (KIT-007/008): the manager's live view of the pass, one row per station, plus the food nobody has collected yet.
public sealed record KitchenMonitoringDto
{
    public DateTime ServerTimeUtc { get; init; }
    public int DelayMinutes { get; init; }
    public int PickupReminderMinutes { get; init; }
    public IReadOnlyList<KitchenStationMonitorDto> Stations { get; init; } = Array.Empty<KitchenStationMonitorDto>();
    public IReadOnlyList<KitchenUncollectedDto> Uncollected { get; init; } = Array.Empty<KitchenUncollectedDto>();
}

public sealed record KitchenStationMonitorDto
{
    public int StationId { get; init; }
    public string StationCode { get; init; } = string.Empty;
    public string StationName { get; init; } = string.Empty;
    public int New { get; init; }
    public int Accepted { get; init; }
    public int Preparing { get; init; }
    public int Ready { get; init; }

    // New/Accepted/Preparing longer than Kitchen.DelayMinutes.
    public int Delayed { get; init; }

    // Ready food waiting longer than the station's reminder interval, and the longest wait among the Ready tickets.
    public int Uncollected { get; init; }
    public int OldestReadyWaitingMinutes { get; init; }

    // Today's business day.
    public int CompletedToday { get; init; }
    public int HandedOverToday { get; init; }
    public int RecalledToday { get; init; }
    public int AmendmentSlipsToday { get; init; }
    public int? AveragePrepSecondsToday { get; init; }
}

public sealed record KitchenUncollectedDto
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public string TableCode { get; init; } = string.Empty;
    public string StationCode { get; init; } = string.Empty;
    public string WaiterName { get; init; } = string.Empty;
    public OrderType OrderType { get; init; }
    public int WaitingMinutes { get; init; }
}
