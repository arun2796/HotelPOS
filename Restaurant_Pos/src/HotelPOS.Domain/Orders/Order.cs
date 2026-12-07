using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Domain.Orders;

public sealed class Order : BaseEntity, IHasRowVersion
{
    private readonly List<OrderItem> _items = new();
    private readonly List<OrderChair> _orderChairs = new();

    private Order()
    {
    }

    public Order(Table table, int waiterId, int guestCount, string? notes)
    {
        if (guestCount < 1)
        {
            throw new DomainException("At least one guest is required.");
        }

        OrderType = OrderType.DineIn;
        TableId = table.Id;
        Table = table;
        WaiterId = waiterId;
        GuestCount = guestCount;
        Notes = Clean(notes);
        Status = OrderStatus.Draft;
        OpenedOnOccupiedTable = table.Status == TableStatus.Occupied;
    }

    public Order(OrderType orderType, int waiterId, int guestCount, string? notes = null,
        string? customerName = null, string? customerPhone = null, string? deliveryAddress = null, string? deliveryNotes = null)
    {
        if (orderType == OrderType.DineIn)
        {
            throw new DomainException("Dine-in orders require a table.");
        }

        OrderType = orderType;
        WaiterId = waiterId;
        GuestCount = guestCount < 1 ? 1 : guestCount;
        Notes = Clean(notes);
        Status = OrderStatus.Draft;
        OpenedOnOccupiedTable = false;
        CustomerName = Clean(customerName);
        CustomerPhone = Clean(customerPhone);
        DeliveryAddress = Clean(deliveryAddress);
        DeliveryNotes = Clean(deliveryNotes);
    }

    public int OrderNumber { get; private set; }
    public OrderType OrderType { get; private set; } = OrderType.DineIn;
    public int? TableId { get; private set; }
    public Table? Table { get; private set; }

    // The joined-tables group this order is the shared order of (Phase 5); null for an order on a single table.
    public int? TableGroupId { get; private set; }
    public TableGroup? TableGroup { get; private set; }

    // Set on an order that was put together with another one (Phase 5): the order its items and tickets went to. The row stays, cancelled.
    public int? ConsolidatedIntoOrderId { get; private set; }

    public void MarkConsolidatedInto(int targetOrderId) => ConsolidatedIntoOrderId = targetOrderId;

    // Set on a supplemental order (Phase 6, AO3): more food ordered after the order was billed or paid. It is a new order with its own
    // bill and tickets that points at the order which started the visit (never at another supplemental one); the paid order stays as it was.
    public int? ParentOrderId { get; private set; }

    public void MarkSupplementalOf(Order parent)
    {
        if (ReferenceEquals(parent, this) || parent.Id == 0)
        {
            throw new DomainException("A supplemental order needs a saved order of its own to follow.", ErrorCodes.ValidationError);
        }

        if (parent.Status is not (OrderStatus.Billed or OrderStatus.Paid or OrderStatus.Completed))
        {
            throw new DomainException(
                $"Order {parent.OrderNumber} is {parent.Status}: add items to it normally. A supplemental order follows an order that is billed or paid.",
                ErrorCodes.InvalidStateTransition);
        }

        ParentOrderId = parent.ParentOrderId ?? parent.Id;
    }
    public string? BillLetter { get; private set; }
    public int WaiterId { get; private set; }
    public int GuestCount { get; private set; }
    public OrderStatus Status { get; private set; }
    public string? Notes { get; private set; }
    public string? CustomerName { get; private set; }
    public string? CustomerPhone { get; private set; }
    public string? DeliveryAddress { get; private set; }
    public string? DeliveryNotes { get; private set; }
    public DateTime? SubmittedAt { get; private set; }
    public DateTime? ServedAt { get; private set; }
    public DateTime? BillRequestedAt { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public int? CancelledBy { get; private set; }
    public string? CancelReason { get; private set; }

    // Guests were seated before the order was opened, so cancelling the order leaves them seated.
    public bool OpenedOnOccupiedTable { get; private set; }

    public int? LockedByUserId { get; private set; }
    public string? LockedByWaiterName { get; private set; }
    public DateTime? LockedAtUtc { get; private set; }

    public uint RowVersion { get; set; }

    // The Idempotency-Key of the request that created this order (unique). The API's key store answers ordinary
    // retries; this catches the retry whose first attempt committed but never answered (client timeout during
    // COMMIT, server stopped right after it), so the same request can never create two orders.
    public Guid? IdempotencyKey { get; private set; }

    // The Idempotency-Key of the last batch appended to this order, for the same reason: an append retried after its
    // first attempt committed returns the order instead of sending the kitchen a second batch.
    public Guid? LastAppendKey { get; private set; }

    public void RecordCreationKey(Guid? key) => IdempotencyKey = key;

    public bool WasAppendedWith(Guid key) => LastAppendKey == key;

    public void RecordAppendKey(Guid? key)
    {
        if (key is not null)
        {
            LastAppendKey = key;
        }
    }

    public IReadOnlyCollection<OrderItem> Items => _items;
    public IReadOnlyCollection<OrderChair> OrderChairs => _orderChairs;

    public void AttachToGroup(TableGroup group)
    {
        TableGroup = group;
        if (group.Id != 0)
        {
            TableGroupId = group.Id;
        }
    }

    public void MoveToTable(Table targetTable)
    {
        Table = targetTable;
        TableId = targetTable.Id;
    }

    public void SetBillLetter(string? billLetter)
    {
        BillLetter = string.IsNullOrWhiteSpace(billLetter)
            ? null
            : billLetter.Trim().ToUpperInvariant();
    }

    public void AcquireEditLock(int userId, string waiterName, DateTime nowUtc)
    {
        LockedByUserId = userId;
        LockedByWaiterName = Clean(waiterName);
        LockedAtUtc = nowUtc;
    }

    public void ReleaseEditLock()
    {
        LockedByUserId = null;
        LockedByWaiterName = null;
        LockedAtUtc = null;
    }

    public void AttachOrderChair(OrderChair orderChair) => _orderChairs.Add(orderChair);

    public void AbsorbItem(OrderItem item)
    {
        item.AssignToBatch(CurrentBatch == 0 ? 1 : CurrentBatch, item.Status);
        _items.Add(item);
    }

    // A merge moves a line that is already with the kitchen: it keeps its own batch, shifted after this order's batches
    // (source batch 2 into a target with 3 batches becomes batch 5), and its status. The ticket moves by the same offset.
    // The line's order key is set here too: change tracking then sees a moved line, whichever order it inspects first. Left to the
    // navigation fix-up alone, finding the source's removal first made EF treat the line as an orphan and cascade into its kitchen
    // ticket lines (InvalidOperationException "association ... severed"), so some combines failed.
    public void AbsorbItemKeepingBatch(OrderItem item, int batchOffset)
    {
        item.AssignToBatch(batchOffset + Math.Max(item.BatchNumber, 1), item.Status);
        if (Id != 0)
        {
            item.MoveToOrder(Id);
        }

        _items.Add(item);
    }

    public bool ReleaseItem(OrderItem item) => _items.Remove(item);

    public bool ReleaseOrderChair(OrderChair orderChair) => _orderChairs.Remove(orderChair);

    public static Order CreateSplitChild(Order source, int guestCount, DateTime nowUtc)
    {
        var child = source.Table is not null
            ? new Order(source.Table, source.WaiterId, Math.Max(1, guestCount), source.Notes)
            : new Order(source.OrderType, source.WaiterId, Math.Max(1, guestCount), source.Notes,
                source.CustomerName, source.CustomerPhone, source.DeliveryAddress, source.DeliveryNotes);
        child.Status = source.Status;
        child.SubmittedAt = source.SubmittedAt ?? nowUtc;
        child.ServedAt = source.ServedAt;
        return child;
    }

    public int CurrentBatch => _items.Count == 0 ? 0 : _items.Max(i => i.BatchNumber);

    public IEnumerable<OrderItem> ActiveItems => _items.Where(i => i.Status != OrderItemStatus.Cancelled);

    public decimal ApproxSubtotal => ActiveItems.Sum(i => i.LineTotal);

    public void UpdateDetails(int guestCount, string? notes)
    {
        if (OrderStateMachine.IsTerminal(Status) || Status == OrderStatus.Paid)
        {
            throw new DomainException($"Order {OrderNumber} is {Status} and can no longer be changed.", ErrorCodes.OrderLocked);
        }

        if (guestCount < 1)
        {
            throw new DomainException("At least one guest is required.");
        }

        GuestCount = guestCount;
        Notes = Clean(notes);
    }

    public void UpdateDeliveryDetails(string? name, string? phone, string? address, string? notes)
    {
        if (OrderStateMachine.IsTerminal(Status) || Status == OrderStatus.Paid)
        {
            throw new DomainException($"Order {OrderNumber} is {Status} and can no longer be changed.", ErrorCodes.OrderLocked);
        }

        CustomerName = Clean(name);
        CustomerPhone = Clean(phone);
        DeliveryAddress = Clean(address);
        DeliveryNotes = Clean(notes);
    }

    public void ReassignWaiter(int waiterId)
    {
        if (OrderStateMachine.IsTerminal(Status) || Status == OrderStatus.Paid)
        {
            throw new DomainException($"Order {OrderNumber} is {Status} and can no longer be reassigned.", ErrorCodes.OrderLocked);
        }

        if (waiterId <= 0)
        {
            throw new DomainException("Choose a waiter for the order.", ErrorCodes.ValidationError);
        }

        WaiterId = waiterId;
    }

    public void ReplaceDraftItems(IEnumerable<OrderItem> items)
    {
        if (Status != OrderStatus.Draft)
        {
            throw new DomainException("Items can be replaced only while the order is a draft.", ErrorCodes.InvalidStateTransition);
        }

        _items.Clear();
        foreach (var item in items)
        {
            item.AssignToBatch(1, OrderItemStatus.Draft);
            _items.Add(item);
        }
    }

    public void Submit(DateTime nowUtc)
    {
        if (Status != OrderStatus.Draft)
        {
            throw new DomainException($"Order {OrderNumber} was already sent to the kitchen.", ErrorCodes.InvalidStateTransition);
        }

        if (_items.Count == 0)
        {
            throw new DomainException("Add at least one item before sending the order.");
        }

        foreach (var item in _items)
        {
            item.MarkSent();
        }

        Status = OrderStatus.Submitted;
        SubmittedAt = nowUtc;
    }

    public int AppendBatch(IReadOnlyCollection<OrderItem> items)
    {
        if (!OrderStateMachine.IsInKitchenBand(Status))
        {
            throw Status == OrderStatus.Draft
                ? new DomainException("The order is still a draft: change its items instead.", ErrorCodes.InvalidStateTransition)
                : new DomainException($"Order {OrderNumber} is {Status} and can no longer take items.", ErrorCodes.OrderLocked);
        }

        if (items.Count == 0)
        {
            throw new DomainException("Add at least one item.");
        }

        var batch = CurrentBatch + 1;
        foreach (var item in items)
        {
            item.AssignToBatch(batch, OrderItemStatus.Sent);
            _items.Add(item);
        }

        return batch;
    }

    public bool ApplyKitchenStatus(OrderStatus derived, DateTime nowUtc)
    {
        if (!OrderStateMachine.IsInKitchenBand(Status) || !OrderStateMachine.IsInKitchenBand(derived) || derived == Status)
        {
            return false;
        }

        Status = derived;
        ServedAt = derived == OrderStatus.Served ? nowUtc : null;
        return true;
    }

    public void RequestBill(DateTime nowUtc, bool allowBeforeReady)
    {
        var allowed = Status is OrderStatus.Served or OrderStatus.Ready
            || ((allowBeforeReady || OrderType != OrderType.DineIn) && OrderStateMachine.IsInKitchenBand(Status));
        if (!allowed)
        {
            throw new DomainException(
                Status is OrderStatus.BillRequested or OrderStatus.Billed
                    ? $"The bill for order {OrderNumber} was already requested."
                    : $"Order {OrderNumber} is {Status}. The bill can be requested once the food is ready.",
                ErrorCodes.InvalidStateTransition);
        }

        Status = OrderStatus.BillRequested;
        BillRequestedAt = nowUtc;
    }

    public void MarkBilled() => MoveTo(OrderStatus.BillRequested, OrderStatus.Billed);

    public void MarkPaid() => MoveTo(OrderStatus.Billed, OrderStatus.Paid);

    public void Close(DateTime nowUtc)
    {
        MoveTo(OrderStatus.Paid, OrderStatus.Completed);
        ClosedAt = nowUtc;
    }

    // The kitchen status is derived again by the caller, so tickets still waiting are not lost.
    public void ReopenFromBill()
    {
        if (Status is not (OrderStatus.BillRequested or OrderStatus.Billed))
        {
            throw new DomainException($"Order {OrderNumber} is {Status} and has no open bill.", ErrorCodes.InvalidStateTransition);
        }

        Status = OrderStatus.Served;
        BillRequestedAt = null;
    }

    public void Cancel(int userId, string? reason, DateTime nowUtc)
    {
        if (!OrderStateMachine.CanTransition(Status, OrderStatus.Cancelled))
        {
            throw new DomainException($"Order {OrderNumber} is {Status} and cannot be cancelled.", ErrorCodes.InvalidStateTransition);
        }

        CancelCore(userId, reason, nowUtc);
    }

    // The source of a consolidation (FLR-007, counter combine): its lines, tickets and chairs have all moved to the target, so it
    // closes from any kitchen status, Served included: two families who already ate and pay together at the counter (busy-day
    // simulation 2026-12-07; plain Cancel refuses Served).
    public void CloseAsConsolidatedSource(int userId, string reason, DateTime nowUtc)
    {
        if (!OrderStateMachine.IsInKitchenBand(Status))
        {
            throw new DomainException($"Order {OrderNumber} is {Status} and cannot be combined.", ErrorCodes.InvalidStateTransition);
        }

        if (ActiveItems.Any())
        {
            throw new DomainException($"Order {OrderNumber} still has lines; move them before closing it.", ErrorCodes.InvalidStateTransition);
        }

        CancelCore(userId, reason, nowUtc);
    }

    private void CancelCore(int userId, string? reason, DateTime nowUtc)
    {
        foreach (var item in _items)
        {
            item.Cancel(userId, reason);
        }

        Status = OrderStatus.Cancelled;
        CancelledAt = nowUtc;
        CancelledBy = userId;
        CancelReason = Clean(reason);
    }

    private void MoveTo(OrderStatus expected, OrderStatus next)
    {
        if (Status != expected)
        {
            throw new DomainException($"Order {OrderNumber} is {Status}, not {expected}.", ErrorCodes.InvalidStateTransition);
        }

        Status = next;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
