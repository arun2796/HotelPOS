using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Menu;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Orders;

public class OrderStateMachineTests
{
    private static readonly HashSet<(OrderStatus From, OrderStatus To)> Allowed = BuildAllowed();

    public static TheoryData<OrderStatus, OrderStatus> EveryPair()
    {
        var data = new TheoryData<OrderStatus, OrderStatus>();
        foreach (var from in Enum.GetValues<OrderStatus>())
        {
            foreach (var to in Enum.GetValues<OrderStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryPair))]
    public void CanTransition_MatchesTheDocumentedStateMachine(OrderStatus from, OrderStatus to)
    {
        OrderStateMachine.CanTransition(from, to).Should().Be(Allowed.Contains((from, to)), $"{from} -> {to}");
    }

    [Fact]
    public void PaidOrders_NeverGoBackToTheKitchen()
    {
        OrderStateMachine.CanTransition(OrderStatus.Paid, OrderStatus.Preparing).Should().BeFalse();
        OrderStateMachine.CanTransition(OrderStatus.Completed, OrderStatus.Served).Should().BeFalse();
    }

    [Theory]
    [InlineData(OrderStatus.Draft, false, true, CancelPermission.Allowed)]
    [InlineData(OrderStatus.Submitted, false, false, CancelPermission.NotOwner)]
    [InlineData(OrderStatus.Accepted, true, false, CancelPermission.Allowed)]
    [InlineData(OrderStatus.Preparing, false, true, CancelPermission.ManagerOnly)]
    [InlineData(OrderStatus.Ready, true, false, CancelPermission.AllowedWithReason)]
    [InlineData(OrderStatus.Served, true, true, CancelPermission.NotCancellable)]
    [InlineData(OrderStatus.Paid, true, true, CancelPermission.NotCancellable)]
    public void CanCancel_FollowsTheRoleRules(OrderStatus status, bool isManager, bool isOwner, CancelPermission expected)
    {
        OrderStateMachine.CanCancel(status, isManager, isOwner).Should().Be(expected);
    }

    private static HashSet<(OrderStatus, OrderStatus)> BuildAllowed()
    {
        var band = new[] { OrderStatus.Submitted, OrderStatus.Accepted, OrderStatus.Preparing, OrderStatus.Ready, OrderStatus.Served };
        var allowed = new HashSet<(OrderStatus, OrderStatus)>
        {
            (OrderStatus.Draft, OrderStatus.Submitted),
            (OrderStatus.Draft, OrderStatus.Cancelled),
            (OrderStatus.Submitted, OrderStatus.Cancelled),
            (OrderStatus.Accepted, OrderStatus.Cancelled),
            (OrderStatus.Preparing, OrderStatus.Cancelled),
            (OrderStatus.Ready, OrderStatus.Cancelled),
            (OrderStatus.Ready, OrderStatus.BillRequested),
            (OrderStatus.Served, OrderStatus.BillRequested),
            (OrderStatus.BillRequested, OrderStatus.Billed),
            (OrderStatus.BillRequested, OrderStatus.Served),
            (OrderStatus.Billed, OrderStatus.Paid),
            (OrderStatus.Billed, OrderStatus.Served),
            (OrderStatus.Billed, OrderStatus.Cancelled),
            (OrderStatus.Paid, OrderStatus.Completed),
        };
        foreach (var from in band)
        {
            foreach (var to in band.Where(t => t != from))
            {
                allowed.Add((from, to));
            }
        }

        return allowed;
    }
}

public class OrderTests
{
    private static readonly DateTime Now = new(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);

    private static Table NewTable() => new("T05", null, 1, 4) { Id = 5 };

    private static OrderItem Item(string name = "Naan", decimal price = 50m, int quantity = 1) =>
        new(1, name, price, quantity, null, null, 5m, 1, new[] { new OrderItemModifier(9, "Butter", 10m) });

    [Fact]
    public void DisplayName_InsertsThePortionBeforeParcel()
    {
        var item = new OrderItem(1, "Chicken Biryani (Parcel)", 190m, 1, null, null, 5m, 1, Array.Empty<OrderItemModifier>(), isParcel: true, packagingCharge: 10m);
        item.SetPortion(42, "Half", 500m, "GM");

        item.DisplayName.Should().Be("Chicken Biryani (Half) (Parcel)");
        item.PortionId.Should().Be(42);
        item.PortionName.Should().Be("Half");
        item.PortionQuantity.Should().Be(500m);
        item.PortionUnit.Should().Be("GM");
    }

    [Fact]
    public void DisplayName_IsTheOldNameWithoutAPortion()
    {
        var item = Item("Naan");

        item.DisplayName.Should().Be("Naan");
        item.PortionName.Should().BeNull();
    }

    [Fact]
    public void ItemDisplayName_Compose_HandlesNoPortionNoParcelAndBoth()
    {
        ItemDisplayName.Compose("Idli", null).Should().Be("Idli");
        ItemDisplayName.Compose("Idli", " ").Should().Be("Idli");
        ItemDisplayName.Compose("Idli", "Half").Should().Be("Idli (Half)");
        ItemDisplayName.Compose("Idli (Parcel)", "Half").Should().Be("Idli (Half) (Parcel)");
    }

    [Fact]
    public void NewOrder_IsADraft_AndRemembersWhetherGuestsWereAlreadySeated()
    {
        var available = new Order(NewTable(), waiterId: 3, guestCount: 2, notes: " window ");
        var occupiedTable = NewTable();
        occupiedTable.Occupy(4, Now);
        var occupied = new Order(occupiedTable, 3, 4, null);

        available.Status.Should().Be(OrderStatus.Draft);
        available.Notes.Should().Be("window");
        available.OpenedOnOccupiedTable.Should().BeFalse();
        occupied.OpenedOnOccupiedTable.Should().BeTrue();
    }

    [Fact]
    public void TablelessOrder_SupportsTakeawayAndDelivery()
    {
        var takeaway = new Order(OrderType.Takeaway, waiterId: 3, guestCount: 1, customerName: "Rahul", customerPhone: "9876543210", notes: "no onions");
        takeaway.OrderType.Should().Be(OrderType.Takeaway);
        takeaway.TableId.Should().BeNull();
        takeaway.Table.Should().BeNull();
        takeaway.CustomerName.Should().Be("Rahul");
        takeaway.CustomerPhone.Should().Be("9876543210");
        takeaway.Status.Should().Be(OrderStatus.Draft);

        var delivery = new Order(OrderType.Delivery, waiterId: 3, guestCount: 1, customerName: "Anita", customerPhone: "9876543211", deliveryAddress: "123 Main St", deliveryNotes: "Call on arrival");
        delivery.OrderType.Should().Be(OrderType.Delivery);
        delivery.TableId.Should().BeNull();
        delivery.DeliveryAddress.Should().Be("123 Main St");
        delivery.DeliveryNotes.Should().Be("Call on arrival");
    }

    [Fact]
    public void Submit_SendsTheDraftItems_AndNeedsAtLeastOne()
    {
        var empty = new Order(NewTable(), 3, 2, null);
        empty.Invoking(o => o.Submit(Now)).Should().Throw<DomainException>();

        var order = new Order(NewTable(), 3, 2, null);
        order.ReplaceDraftItems(new[] { Item(), Item("Lassi") });
        order.Submit(Now);

        order.Status.Should().Be(OrderStatus.Submitted);
        order.SubmittedAt.Should().Be(Now);
        order.Items.Should().OnlyContain(i => i.Status == OrderItemStatus.Sent && i.BatchNumber == 1);
        order.Invoking(o => o.Submit(Now)).Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void AppendBatch_NumbersBatches_AndIsRefusedForDraftsAndBilledOrders()
    {
        var order = new Order(NewTable(), 3, 2, null);
        order.ReplaceDraftItems(new[] { Item() });
        order.Invoking(o => o.AppendBatch(new[] { Item() })).Should().Throw<DomainException>();
        order.Submit(Now);

        order.AppendBatch(new[] { Item("Coke") }).Should().Be(2);
        order.AppendBatch(new[] { Item("Kulfi"), Item("Lassi") }).Should().Be(3);

        order.Items.Select(i => i.BatchNumber).Should().Equal(1, 2, 3, 3);
    }

    [Fact]
    public void LineTotals_IncludeModifiers_AndCancelledItemsAreLeftOut()
    {
        var order = new Order(NewTable(), 3, 2, null);
        order.ReplaceDraftItems(new[] { Item(price: 50m, quantity: 2) });

        order.ApproxSubtotal.Should().Be(120m);
        order.Cancel(3, "Guests left", Now);
        order.ApproxSubtotal.Should().Be(0m);
        order.Status.Should().Be(OrderStatus.Cancelled);
    }

    [Fact]
    public void Table_FollowsTheOrder_AndCancellingRestoresWhatWasThereBefore()
    {
        var table = NewTable();
        var order = new Order(table, 3, 2, null);
        table.EnsureCanTakeNewOrder();
        TableOccupancy.Apply(table, new[] { new GroupState(1, order.Status, order.GuestCount, Now, false, order) }, 0, Now);

        table.Status.Should().Be(TableStatus.Ordering);
        table.GuestCount.Should().Be(2);
        table.CanTakeNewOrder.Should().BeFalse();
        table.Invoking(t => t.EnsureCanTakeNewOrder()).Should().Throw<DomainException>()
            .Which.Code.Should().Be(ErrorCodes.TableNotAvailable);

        TableOccupancy.Apply(table, new[] { new GroupState(1, OrderStatus.Submitted, order.GuestCount, Now, false, order) }, 0, Now);
        table.Status.Should().Be(TableStatus.Preparing);

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 0, Now);
        table.Status.Should().Be(TableStatus.Available);
        table.GuestCount.Should().BeNull();

        table.Occupy(3, Now);
        var seatedOrder = new Order(table, 3, 3, null);
        TableOccupancy.Apply(table, new[] { new GroupState(2, seatedOrder.Status, 3, Now, false, seatedOrder) }, 0, Now);
        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 0, Now, keepSeated: true);
        table.Status.Should().Be(TableStatus.Occupied);
        table.GuestCount.Should().Be(3);
    }

    [Fact]
    public void OutOfServiceTable_CannotTakeAnOrder()
    {
        var table = NewTable();
        table.SetOutOfService();

        table.CanTakeNewOrder.Should().BeFalse();
    }

    [Fact]
    public void Order_TakeawayAndDelivery_DoNotRequireATable()
    {
        var takeaway = new Order(OrderType.Takeaway, waiterId: 2, guestCount: 1, notes: "no onions");
        takeaway.OrderType.Should().Be(OrderType.Takeaway);
        takeaway.TableId.Should().BeNull();
        takeaway.Table.Should().BeNull();
        takeaway.Status.Should().Be(OrderStatus.Draft);

        var delivery = new Order(OrderType.Delivery, waiterId: 2, guestCount: 1, notes: null,
            customerName: "Alice", customerPhone: "9876543210", deliveryAddress: "123 Main St", deliveryNotes: "Ring bell");
        delivery.OrderType.Should().Be(OrderType.Delivery);
        delivery.TableId.Should().BeNull();
        delivery.CustomerName.Should().Be("Alice");
        delivery.CustomerPhone.Should().Be("9876543210");
        delivery.DeliveryAddress.Should().Be("123 Main St");
        delivery.DeliveryNotes.Should().Be("Ring bell");
    }

    [Fact]
    public void Order_DineInWithoutTable_Throws()
    {
        var act = () => new Order(OrderType.DineIn, waiterId: 2, guestCount: 2, notes: null);
        act.Should().Throw<DomainException>().WithMessage("*Dine-in orders require a table*");
    }
}
