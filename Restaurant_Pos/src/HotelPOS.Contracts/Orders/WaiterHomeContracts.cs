using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Orders;

// Phase 7 (WT2): one answer for the waiter home. Every list is the signed-in waiter's own (Order.WaiterId == me),
// except AvailableTables, which is the floor's free tables.
public sealed record WaiterHomeDto
{
    public DateTime ServerTimeUtc { get; init; }

    // My open customer groups (an order is one group): sent, not yet paid or cancelled, and not a held draft.
    public IReadOnlyList<OrderSummaryDto> Groups { get; init; } = Array.Empty<OrderSummaryDto>();

    // Tickets of my groups the kitchen has not finished (New, Accepted, Preparing), oldest first.
    public IReadOnlyList<WaiterTicketDto> PendingTickets { get; init; } = Array.Empty<WaiterTicketDto>();

    // Tickets of my groups that are Ready: one row per ticket, so a pickup confirms exactly that ticket.
    public IReadOnlyList<WaiterTicketDto> ReadyTickets { get; init; } = Array.Empty<WaiterTicketDto>();

    // My groups whose bill is asked for or issued and not yet paid ("Payment pending"): per group, never per table.
    public IReadOnlyList<OrderSummaryDto> BillRequests { get; init; } = Array.Empty<OrderSummaryDto>();

    // My held (draft) orders kept on the server.
    public IReadOnlyList<OrderSummaryDto> HeldOrders { get; init; } = Array.Empty<OrderSummaryDto>();

    public IReadOnlyList<WaiterAvailableTableDto> AvailableTables { get; init; } = Array.Empty<WaiterAvailableTableDto>();

    public int MyTableCount { get; init; }
    public int AvailableTableCount { get; init; }
}

public sealed record WaiterTicketDto
{
    public int Id { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public int? TableId { get; init; }
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public int BatchNumber { get; init; }
    public string? SeatCode { get; init; }
    public KitchenOrderStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? ReadyAtUtc { get; init; }

    // Dish count (quantities of items not cancelled) and the first few names, e.g. "2 x Dosa, Tea".
    public int ItemCount { get; init; }
    public string ItemSummary { get; init; } = string.Empty;
}

public sealed record WaiterAvailableTableDto
{
    public int Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string SectionName { get; init; } = string.Empty;
    public int Capacity { get; init; }
}

// Phase 7 (WT3): a dish the floor ordered often in the last days (GET api/menu/frequent).
public sealed record FrequentItemDto
{
    public int MenuItemId { get; init; }
    public int Quantity { get; init; }
}
