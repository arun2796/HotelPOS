using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Kitchen;

public static class KitchenOrderStateMachine
{
    public static bool IsOpen(KitchenOrderStatus status) => status is not (KitchenOrderStatus.Completed or KitchenOrderStatus.Cancelled);

    public static bool CanTransition(KitchenOrderStatus from, KitchenOrderStatus to) => (from, to) switch
    {
        // Accept starts preparation (KT1), so nothing moves to Accepted any more; a row persisted as Accepted before that
        // can still be cooked, finished or cancelled.
        (KitchenOrderStatus.New, KitchenOrderStatus.Preparing) => true,
        (KitchenOrderStatus.Accepted, KitchenOrderStatus.Preparing or KitchenOrderStatus.Ready) => true,
        (KitchenOrderStatus.Preparing, KitchenOrderStatus.Ready) => true,
        (KitchenOrderStatus.Ready, KitchenOrderStatus.Completed or KitchenOrderStatus.Preparing) => true,
        (KitchenOrderStatus.New or KitchenOrderStatus.Accepted or KitchenOrderStatus.Preparing or KitchenOrderStatus.Ready, KitchenOrderStatus.Cancelled) => true,
        _ => false,
    };
}

public sealed class KitchenOrder : BaseEntity, IHasRowVersion
{
    private readonly List<KitchenOrderItem> _items = new();

    private KitchenOrder()
    {
    }

    public KitchenOrder(Order order, int batchNumber, int stationId, string ticketNumber, IEnumerable<OrderItem> items, string? seatCode = null)
    {
        SeatCode = string.IsNullOrWhiteSpace(seatCode) ? null : seatCode.Trim().ToUpperInvariant();
        OrderId = order.Id;
        Order = order;
        BatchNumber = batchNumber;
        PreparationStationId = stationId;
        TicketNumber = ticketNumber;
        Status = KitchenOrderStatus.New;
        _items.AddRange(items.Select(i => new KitchenOrderItem(this, i)));
        if (_items.Count == 0)
        {
            throw new DomainException("A kitchen ticket needs at least one item.");
        }
    }

    public int OrderId { get; private set; }

    // The order this ticket came from when its order was merged into another one (the audit trail of a consolidation).
    public int? MergedFromOrderId { get; private set; }
    public Order? Order { get; private set; }
    public string TicketNumber { get; private set; } = string.Empty;
    public int BatchNumber { get; private set; }
    public int PreparationStationId { get; private set; }

    // The seat group this ticket is for; null for the whole table.
    public string? SeatCode { get; private set; }
    public KitchenOrderStatus Status { get; private set; }
    public DateTime? AcceptedAt { get; private set; }
    public int? AcceptedBy { get; private set; }
    public DateTime? StartedAt { get; private set; }
    public DateTime? ReadyAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public int? CompletedBy { get; private set; }

    // How the ticket left the pass; null until it is Completed (and for rows completed before KIT-004 until the backfill ran).
    public PickupKind? PickupKind { get; private set; }
    public DateTime? CancelledAt { get; private set; }

    // KIT-010: the header the ticket was created with. Null on rows created before Phase 8 (readers fall back to live data).
    public string? TableLabelAtCreate { get; private set; }
    public string? ChairsLabelAtCreate { get; private set; }
    public string? WaiterNameAtCreate { get; private set; }

    // KIT-005: how many times the ticket was recalled from Ready, and the last reason.
    public int RecallCount { get; private set; }
    public string? LastRecallReason { get; private set; }
    public DateTime? LastRecalledAt { get; private set; }

    // KIT-008: the last time the waiter and managers were re-pinged about uncollected Ready food (null = never).
    public DateTime? UncollectedNotifiedAt { get; private set; }

    // Who collected a counter handover (free text: the customer or the delivery rider), BD-05.
    public string? CollectedBy { get; private set; }
    public uint RowVersion { get; set; }

    public IReadOnlyCollection<KitchenOrderItem> Items => _items;

    public bool IsOpen => KitchenOrderStateMachine.IsOpen(Status);

    // KT1: Accept is the only step between New and Preparing. The cook starts the moment the ticket is accepted, so the
    // start time is stamped here; Start stays for old clients and does the same thing.
    public void Accept(int userId, DateTime nowUtc) => Start(userId, nowUtc);

    public void Start(int userId, DateTime nowUtc)
    {
        if (Status == KitchenOrderStatus.New)
        {
            AcceptedAt = nowUtc;
            AcceptedBy = userId;
        }

        MoveTo(KitchenOrderStatus.Preparing);
        StartedAt ??= nowUtc;
    }

    public void MarkReady(DateTime nowUtc)
    {
        MoveTo(KitchenOrderStatus.Ready);
        ReadyAt = nowUtc;
    }

    // Only a ticket that was marked Ready can be called back to the stove (a New or Accepted ticket has nothing to recall).
    public void Recall(string? reason = null, DateTime? nowUtc = null)
    {
        if (Status != KitchenOrderStatus.Ready)
        {
            throw new DomainException($"Ticket {TicketNumber} is {Status}; only a Ready ticket can be recalled.", ErrorCodes.InvalidStateTransition);
        }

        MoveTo(KitchenOrderStatus.Preparing);
        ReadyAt = null;
        UncollectedNotifiedAt = null;
        RecallCount++;
        LastRecallReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        LastRecalledAt = nowUtc;
    }

    public void Complete(int userId, DateTime nowUtc, PickupKind kind = Contracts.Enums.PickupKind.WaiterPickup)
    {
        MoveTo(KitchenOrderStatus.Completed);
        CompletedAt = nowUtc;
        CompletedBy = userId;
        PickupKind = kind;
    }

    // A takeaway or delivery order is handed over at the counter by the cashier or manager, not carried by a waiter (BD-05, KIT-004).
    public void HandOver(int userId, DateTime nowUtc, string? collectedBy = null)
    {
        Complete(userId, nowUtc, Contracts.Enums.PickupKind.CounterHandover);
        CollectedBy = string.IsNullOrWhiteSpace(collectedBy) ? null : collectedBy.Trim();
    }

    // KIT-010: written once, when the ticket is created.
    public void SnapshotHeader(string? tableLabel, string? chairsLabel, string? waiterName)
    {
        TableLabelAtCreate = tableLabel;
        ChairsLabelAtCreate = chairsLabel;
        WaiterNameAtCreate = waiterName;
    }

    public void MarkUncollectedNotified(DateTime nowUtc) => UncollectedNotifiedAt = nowUtc;

    // ORD-007: the ticket line follows a quantity reduction of its order line.
    public void ReduceItemQuantity(int orderItemId, int newQuantity)
    {
        var item = _items.FirstOrDefault(i => i.OrderItemId == orderItemId) ?? throw new DomainException("The item is not on this ticket.");
        item.ReduceTo(newQuantity);
    }

    // A merge moves the ticket, still live and with the number it was printed with, to the order that absorbed its
    // order. The batch moves with its items so ticket and items keep agreeing (KIT-001).
    public void ReassignOrder(Order target, int batchOffset)
    {
        MergedFromOrderId = OrderId;
        Order = target;
        OrderId = target.Id;
        BatchNumber += batchOffset;
    }

    // A paid bill only closes food that is already cooked (Ready): nobody is going to carry it to the table any more.
    // New, Accepted and Preparing tickets stay open so paid food that is not cooked yet still reaches the kitchen board
    // (BIL-001, KIT-002).
    public void CloseOnSettle(int userId, DateTime nowUtc)
    {
        if (Status != KitchenOrderStatus.Ready)
        {
            return;
        }

        Status = KitchenOrderStatus.Completed;
        CompletedAt = nowUtc;
        CompletedBy = userId;
        PickupKind = Contracts.Enums.PickupKind.SettledHandover;
    }

    public void Cancel(DateTime nowUtc)
    {
        if (!IsOpen)
        {
            return;
        }

        MoveTo(KitchenOrderStatus.Cancelled);
        CancelledAt = nowUtc;
        foreach (var item in _items)
        {
            item.MarkCancelled();
        }
    }

    // Returns true when this was the last open item, which cancels the whole ticket.
    public bool CancelItem(int orderItemId, DateTime nowUtc)
    {
        var item = _items.FirstOrDefault(i => i.OrderItemId == orderItemId)
            ?? throw new DomainException("The item is not on this ticket.");
        item.MarkCancelled();
        if (_items.All(i => i.IsCancelled))
        {
            Cancel(nowUtc);
            return true;
        }

        return false;
    }

    private void MoveTo(KitchenOrderStatus target)
    {
        if (!KitchenOrderStateMachine.CanTransition(Status, target))
        {
            throw new DomainException($"Ticket {TicketNumber} is {Status} and cannot become {target}.", ErrorCodes.InvalidStateTransition);
        }

        Status = target;
    }
}

public sealed class KitchenOrderItem
{
    private KitchenOrderItem()
    {
    }

    internal KitchenOrderItem(KitchenOrder ticket, OrderItem item)
    {
        KitchenOrder = ticket;
        OrderItem = item;
        OrderItemId = item.Id;
        Quantity = item.Quantity;
    }

    public int Id { get; private set; }
    public int KitchenOrderId { get; private set; }
    public KitchenOrder? KitchenOrder { get; private set; }
    public int OrderItemId { get; private set; }
    public OrderItem? OrderItem { get; private set; }
    public int Quantity { get; private set; }
    public bool IsCancelled { get; private set; }

    internal void MarkCancelled() => IsCancelled = true;

    internal void ReduceTo(int newQuantity)
    {
        if (newQuantity < 1 || newQuantity >= Quantity)
        {
            throw new DomainException("The new quantity must be at least 1 and less than the ordered quantity.");
        }

        Quantity = newQuantity;
    }
}

public static class OrderStatusDeriver
{
    // docs/02 § 4.1. Null when no ticket is left open or completed (everything cancelled): the status stays as it is.
    public static OrderStatus? Derive(IEnumerable<KitchenOrderStatus> ticketStatuses)
    {
        var live = ticketStatuses.Where(s => s != KitchenOrderStatus.Cancelled).ToList();
        if (live.Count == 0)
        {
            return null;
        }

        if (live.All(s => s == KitchenOrderStatus.Completed))
        {
            return OrderStatus.Served;
        }

        var open = live.Where(s => s != KitchenOrderStatus.Completed).ToList();
        if (open.All(s => s == KitchenOrderStatus.Ready))
        {
            return OrderStatus.Ready;
        }

        if (open.Contains(KitchenOrderStatus.Preparing))
        {
            return OrderStatus.Preparing;
        }

        return open.Contains(KitchenOrderStatus.Accepted) ? OrderStatus.Accepted : OrderStatus.Submitted;
    }
}
