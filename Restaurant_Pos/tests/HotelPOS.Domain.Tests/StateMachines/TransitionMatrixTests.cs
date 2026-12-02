using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.StateMachines;

// Pins the tables in .chatgpt/enterprise-pos-final/07_STATE_TRANSITION_MATRIX.md. Every (from, to) pair is enumerated, so
// a code change that adds or removes a transition fails here until the document and this list are changed together.
public class TransitionMatrixTests
{
    // 07 § "Order" — kitchen band = Submitted, Accepted, Preparing, Ready, Served (derived from tickets, any order).
    private static readonly OrderStatus[] OrderKitchenBand =
    {
        OrderStatus.Submitted, OrderStatus.Accepted, OrderStatus.Preparing, OrderStatus.Ready, OrderStatus.Served,
    };

    private static readonly HashSet<(OrderStatus, OrderStatus)> OrderAllowed = BuildOrderAllowed();

    private static HashSet<(OrderStatus, OrderStatus)> BuildOrderAllowed()
    {
        var allowed = new HashSet<(OrderStatus, OrderStatus)>
        {
            (OrderStatus.Draft, OrderStatus.Submitted),
            (OrderStatus.Draft, OrderStatus.Cancelled),
            (OrderStatus.Submitted, OrderStatus.Cancelled),
            (OrderStatus.Accepted, OrderStatus.Cancelled),
            (OrderStatus.Preparing, OrderStatus.Cancelled),
            (OrderStatus.Ready, OrderStatus.Cancelled),
            (OrderStatus.Served, OrderStatus.BillRequested),
            (OrderStatus.Ready, OrderStatus.BillRequested),
            (OrderStatus.BillRequested, OrderStatus.Billed),
            (OrderStatus.BillRequested, OrderStatus.Served),
            (OrderStatus.Billed, OrderStatus.Paid),
            (OrderStatus.Billed, OrderStatus.Served),
            (OrderStatus.Billed, OrderStatus.Cancelled),
            (OrderStatus.Paid, OrderStatus.Completed),
        };
        foreach (var from in OrderKitchenBand)
        {
            foreach (var to in OrderKitchenBand)
            {
                if (from != to)
                {
                    allowed.Add((from, to));
                }
            }
        }

        return allowed;
    }

    public static TheoryData<OrderStatus, OrderStatus, bool> OrderPairs()
    {
        var data = new TheoryData<OrderStatus, OrderStatus, bool>();
        foreach (var from in Enum.GetValues<OrderStatus>())
        {
            foreach (var to in Enum.GetValues<OrderStatus>())
            {
                data.Add(from, to, OrderAllowed.Contains((from, to)));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(OrderPairs))]
    public void OrderTransitions_MatchTheDocumentedMatrix(OrderStatus from, OrderStatus to, bool allowed)
    {
        OrderStateMachine.CanTransition(from, to).Should().Be(allowed, $"07 says {from} -> {to} is {(allowed ? "allowed" : "not allowed")}");
    }

    // 07 § "Kitchen ticket".
    private static readonly HashSet<(KitchenOrderStatus, KitchenOrderStatus)> KitchenAllowed = new()
    {
        (KitchenOrderStatus.New, KitchenOrderStatus.Preparing),
        (KitchenOrderStatus.New, KitchenOrderStatus.Cancelled),
        (KitchenOrderStatus.Accepted, KitchenOrderStatus.Preparing),
        (KitchenOrderStatus.Accepted, KitchenOrderStatus.Ready),
        (KitchenOrderStatus.Accepted, KitchenOrderStatus.Cancelled),
        (KitchenOrderStatus.Preparing, KitchenOrderStatus.Ready),
        (KitchenOrderStatus.Preparing, KitchenOrderStatus.Cancelled),
        (KitchenOrderStatus.Ready, KitchenOrderStatus.Preparing),
        (KitchenOrderStatus.Ready, KitchenOrderStatus.Completed),
        (KitchenOrderStatus.Ready, KitchenOrderStatus.Cancelled),
    };

    public static TheoryData<KitchenOrderStatus, KitchenOrderStatus, bool> KitchenPairs()
    {
        var data = new TheoryData<KitchenOrderStatus, KitchenOrderStatus, bool>();
        foreach (var from in Enum.GetValues<KitchenOrderStatus>())
        {
            foreach (var to in Enum.GetValues<KitchenOrderStatus>())
            {
                data.Add(from, to, KitchenAllowed.Contains((from, to)));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(KitchenPairs))]
    public void KitchenTransitions_MatchTheDocumentedMatrix(KitchenOrderStatus from, KitchenOrderStatus to, bool allowed)
    {
        KitchenOrderStateMachine.CanTransition(from, to).Should().Be(allowed, $"07 says {from} -> {to} is {(allowed ? "allowed" : "not allowed")}");
    }

    [Fact]
    public void KitchenAndOrderEnums_HaveNoUndocumentedValues()
    {
        // A new enum value must get rows in 07 (and pairs above) before it can ship.
        Enum.GetValues<OrderStatus>().Should().HaveCount(11);
        Enum.GetValues<KitchenOrderStatus>().Should().HaveCount(6);
    }
}
