using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Billing;

// PAY-004: the terminal tells the server how the receipt of a payment ended, so the closed bill can show "receipt not printed" and offer a reprint.
// Never creates an invoice or a payment.
public sealed record RecordReceiptPrintRequest
{
    public ReceiptPrintStatus Status { get; init; }
}

// BIL-012: one bill for several orders that already have an unpaid bill. The first id is the target (its order keeps the bill); the others are merged into it.
public sealed record CombineBillsRequest
{
    public IReadOnlyList<int> BillIds { get; init; } = Array.Empty<int>();
}

// BIL-011: what the cashier workspace shows besides the bill queue, in one call (GET api/cashier/workspace). Read-only.
public sealed record CashierWorkspaceDto
{
    public DateTime ServerTimeUtc { get; init; }

    // Sent orders (not held, not paid, not cancelled) that still have no bill: the counter can open them and ask for the bill.
    public IReadOnlyList<Orders.OrderSummaryDto> ActiveOrders { get; init; } = Array.Empty<Orders.OrderSummaryDto>();

    // Held (draft) orders kept on the server, any waiter or counter; the cashier resumes them in the order builder.
    public IReadOnlyList<Orders.OrderSummaryDto> HeldOrders { get; init; } = Array.Empty<Orders.OrderSummaryDto>();

    // Takeaway and delivery tickets that are Ready and not yet collected: the cashier hands the food over (kitchen.handover).
    public IReadOnlyList<CounterTicketDto> CounterTickets { get; init; } = Array.Empty<CounterTicketDto>();
}

public sealed record CounterTicketDto
{
    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderId { get; init; }
    public int OrderNumber { get; init; }
    public OrderType OrderType { get; init; }
    public string? CustomerName { get; init; }
    public string? CustomerPhone { get; init; }
    public DateTime? ReadyAtUtc { get; init; }

    // True when the order's bill is already paid (the customer can simply take the food); false means "collect payment first".
    public bool IsPaid { get; init; }
    public int ItemCount { get; init; }
    public string ItemSummary { get; init; } = string.Empty;
}
