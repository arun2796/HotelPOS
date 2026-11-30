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

    public void ReassignOrder(Order targetOrder)
    {
        Order = targetOrder;
        OrderId = targetOrder.Id;
    }

    public void Release(DateTime nowUtc)
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        ReleasedAtUtc = nowUtc;
    }
}
