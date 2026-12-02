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
    public string WaiterName { get; init; } = string.Empty;
    public int StationId { get; init; }
    public string StationCode { get; init; } = string.Empty;

    // The seat group the ticket is for ("T01A+B"); empty for the whole table. A ticket never mixes seat groups.
    public string? SeatCode { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? KotHeader { get; init; }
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
