using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Domain.Orders;

public sealed class OrderChair : BaseEntity
{
    private OrderChair()
    {
    }

    public OrderChair(int orderId, Chair chair, DateTime nowUtc)
    {
        OrderId = orderId;
        ChairId = chair.Id;
        Chair = chair;
        IsActive = true;
        AssignedAtUtc = nowUtc;
    }

    public OrderChair(Order order, Chair chair, DateTime nowUtc)
    {
        Order = order;
        OrderId = order.Id;
        Chair = chair;
        ChairId = chair.Id;
        IsActive = true;
        AssignedAtUtc = nowUtc;
    }

    public int OrderId { get; private set; }
    public Order? Order { get; private set; }
    public int ChairId { get; private set; }
    public Chair? Chair { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime AssignedAtUtc { get; private set; }
    public DateTime? ReleasedAtUtc { get; private set; }

    // A draft that was never sent holds its chairs only until this moment (BD-02); null for a sent order.
    public DateTime? HoldExpiresAtUtc { get; private set; }

    // Why the link ended; null while active and for links that ended before reasons were recorded.
    public ChairReleaseReason? ReleaseReason { get; private set; }

    public void ReassignOrder(Order targetOrder)
    {
        Order = targetOrder;
        OrderId = targetOrder.Id;
    }

    public void SetHold(DateTime? expiresAtUtc) => HoldExpiresAtUtc = expiresAtUtc;

    public void Release(DateTime nowUtc, ChairReleaseReason? reason = null)
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        ReleasedAtUtc = nowUtc;
        ReleaseReason = reason;
        HoldExpiresAtUtc = null;
    }
}
