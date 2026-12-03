using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Realtime;

public sealed record KitchenTicketCreatedEvent : RealtimeEvent
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int StationId { get; init; }
    public int ItemCount { get; init; }
}

public sealed record KitchenTicketUpdatedEvent : RealtimeEvent
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int StationId { get; init; }
    public KitchenOrderStatus Status { get; init; }
}

// Used for OrderAccepted, OrderPreparing, OrderReady and OrderServed.
public sealed record OrderProgressEvent : RealtimeEvent
{
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public int? TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int WaiterId { get; init; }
    public OrderStatus Status { get; init; }
    public IReadOnlyList<string> ReadyTicketNumbers { get; init; } = Array.Empty<string>();
}

// KIT-005: a Ready ticket went back to the stove. Sent to the order's waiter and the kitchen/monitoring roles.
public sealed record KitchenTicketRecalledEvent : RealtimeEvent
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int StationId { get; init; }
    public int WaiterId { get; init; }
    public string Reason { get; init; } = string.Empty;
}

// ORD-006 / PRN-005: a line already with the kitchen was cancelled or changed; the station prints the CANCEL/AMEND slip (VoidTicketId).
public sealed record KitchenTicketAmendedEvent : RealtimeEvent
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int StationId { get; init; }
    public int VoidTicketId { get; init; }
    public string SlipNumber { get; init; } = string.Empty;
    public AmendKind Kind { get; init; }
}

// KIT-004: takeaway/delivery food handed over at the counter.
public sealed record KitchenTicketHandedOverEvent : RealtimeEvent
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public int StationId { get; init; }
    public string? CollectedBy { get; init; }
}

// KIT-008: cooked food has been waiting for pickup longer than Kitchen.PickupReminderMinutes. Re-sent every reminder interval.
public sealed record KitchenTicketUncollectedEvent : RealtimeEvent
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public int StationId { get; init; }
    public int WaiterId { get; init; }
    public int WaitingMinutes { get; init; }
}
