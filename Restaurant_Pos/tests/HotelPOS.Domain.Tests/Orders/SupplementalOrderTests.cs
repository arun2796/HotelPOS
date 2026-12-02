using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Orders;

// Phase 6 Task 4 (AO3, ORD-008): a paid or part-paid order is never changed; more food goes on a linked supplemental order.
public class SupplementalOrderTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private static Table NewTable() => new("T05", null, 1, 4) { Id = 5 };

    private static Order OrderIn(OrderStatus target, int id = 100)
    {
        var order = new Order(NewTable(), waiterId: 1, guestCount: 2, notes: null) { Id = id };
        order.ReplaceDraftItems(new[] { new OrderItem(1, "Naan", 50m, 1, null, null, 5m, 1, Array.Empty<OrderItemModifier>()) });
        if (target == OrderStatus.Draft)
        {
            return order;
        }

        order.Submit(Now);
        if (target == OrderStatus.Submitted)
        {
            return order;
        }

        order.ApplyKitchenStatus(OrderStatus.Served, Now);
        order.RequestBill(Now, allowBeforeReady: true);
        if (target == OrderStatus.BillRequested)
        {
            return order;
        }

        order.MarkBilled();
        if (target == OrderStatus.Billed)
        {
            return order;
        }

        order.MarkPaid();
        if (target == OrderStatus.Completed)
        {
            order.Close(Now);
        }

        return order;
    }

    [Theory]
    [InlineData(OrderStatus.Billed)]
    [InlineData(OrderStatus.Paid)]
    [InlineData(OrderStatus.Completed)]
    public void MarkSupplementalOf_LinksTheNewOrderToThePaidOne(OrderStatus parentStatus)
    {
        var parent = OrderIn(parentStatus);
        var child = new Order(parent.Table!, waiterId: 1, guestCount: 2, notes: null);

        child.MarkSupplementalOf(parent);

        child.ParentOrderId.Should().Be(100);
    }

    [Fact]
    public void MarkSupplementalOf_ASupplementalOrder_PointsAtTheOriginalOrder()
    {
        var parent = OrderIn(OrderStatus.Completed);
        var first = OrderIn(OrderStatus.Completed, id: 101);
        first.MarkSupplementalOf(parent);
        var second = new Order(parent.Table!, 1, 2, null);

        second.MarkSupplementalOf(first);

        second.ParentOrderId.Should().Be(100, "every supplemental order links to the order that started the visit");
    }

    [Theory]
    [InlineData(OrderStatus.Draft)]
    [InlineData(OrderStatus.Submitted)]
    [InlineData(OrderStatus.BillRequested)]
    public void MarkSupplementalOf_RefusesAnOrderThatStillTakesItemsOrWaitsForItsBill(OrderStatus parentStatus)
    {
        var parent = OrderIn(parentStatus);
        var child = new Order(parent.Table!, 1, 2, null);

        var act = () => child.MarkSupplementalOf(parent);

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        child.ParentOrderId.Should().BeNull();
    }

    [Fact]
    public void MarkSupplementalOf_RefusesAnOrderWithoutAnId_AndAnOrderOfItsOwn()
    {
        var parent = OrderIn(OrderStatus.Completed);
        var unsaved = new Order(parent.Table!, 1, 2, null);
        var act = () => new Order(parent.Table!, 1, 2, null).MarkSupplementalOf(unsaved);
        act.Should().Throw<DomainException>();

        var self = OrderIn(OrderStatus.Completed);
        var actSelf = () => self.MarkSupplementalOf(self);
        actSelf.Should().Throw<DomainException>();
    }
}
