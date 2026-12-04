using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Kitchen;

public class KitchenTicketTests
{
    private static readonly DateTime Now = new(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);

    public static TheoryData<KitchenOrderStatus, KitchenOrderStatus, bool> Transitions()
    {
        var allowed = new HashSet<(KitchenOrderStatus, KitchenOrderStatus)>
        {
            (KitchenOrderStatus.New, KitchenOrderStatus.Preparing),
            (KitchenOrderStatus.Accepted, KitchenOrderStatus.Preparing),
            (KitchenOrderStatus.Accepted, KitchenOrderStatus.Ready),
            (KitchenOrderStatus.Preparing, KitchenOrderStatus.Ready),
            (KitchenOrderStatus.Ready, KitchenOrderStatus.Completed),
            (KitchenOrderStatus.Ready, KitchenOrderStatus.Preparing),
            (KitchenOrderStatus.New, KitchenOrderStatus.Cancelled),
            (KitchenOrderStatus.Accepted, KitchenOrderStatus.Cancelled),
            (KitchenOrderStatus.Preparing, KitchenOrderStatus.Cancelled),
            (KitchenOrderStatus.Ready, KitchenOrderStatus.Cancelled),
        };
        var data = new TheoryData<KitchenOrderStatus, KitchenOrderStatus, bool>();
        foreach (var from in Enum.GetValues<KitchenOrderStatus>())
        {
            foreach (var to in Enum.GetValues<KitchenOrderStatus>())
            {
                data.Add(from, to, allowed.Contains((from, to)));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Transitions))]
    public void Transitions_FollowTheTicketStateMachine(KitchenOrderStatus from, KitchenOrderStatus to, bool allowed)
    {
        KitchenOrderStateMachine.CanTransition(from, to).Should().Be(allowed);
    }

    // KT1: Accept is the one step from New; it starts the cooking clock too.
    [Fact]
    public void Accept_MovesANewTicketDirectlyToPreparing_AndStampsStartedAt()
    {
        var ticket = NewTicket(out _);

        ticket.Accept(5, Now);

        ticket.Status.Should().Be(KitchenOrderStatus.Preparing);
        ticket.AcceptedBy.Should().Be(5);
        ticket.AcceptedAt.Should().Be(Now);
        ticket.StartedAt.Should().Be(Now);
    }

    // A row persisted as Accepted before KT1 must not be stranded: it can still be cooked, finished and called back.
    [Fact]
    public void LegacyAcceptedTicket_CanBeMarkedReady()
    {
        var ticket = NewTicket(out _);
        MakeLegacyAccepted(ticket);

        ticket.MarkReady(Now.AddMinutes(8));

        ticket.Status.Should().Be(KitchenOrderStatus.Ready);
        ticket.ReadyAt.Should().Be(Now.AddMinutes(8));
    }

    [Fact]
    public void LegacyAcceptedTicket_AcceptOrStartMovesItToPreparing_KeepingItsAcceptStamp()
    {
        var ticket = NewTicket(out _);
        MakeLegacyAccepted(ticket);

        ticket.Accept(6, Now.AddMinutes(3));

        ticket.Status.Should().Be(KitchenOrderStatus.Preparing);
        ticket.AcceptedAt.Should().Be(Now);
        ticket.AcceptedBy.Should().Be(5);
        ticket.StartedAt.Should().Be(Now.AddMinutes(3));
    }

    [Fact]
    public void Workflow_RecordsWhoAndWhen_AndStartFromNewAcceptsImplicitly()
    {
        var ticket = NewTicket(out _);

        ticket.Start(5, Now);
        ticket.MarkReady(Now.AddMinutes(9));
        ticket.Recall();
        ticket.MarkReady(Now.AddMinutes(11));
        ticket.Complete(6, Now.AddMinutes(12));

        ticket.AcceptedBy.Should().Be(5);
        ticket.AcceptedAt.Should().Be(Now);
        ticket.StartedAt.Should().Be(Now);
        ticket.ReadyAt.Should().Be(Now.AddMinutes(11));
        ticket.CompletedBy.Should().Be(6);
        ticket.Status.Should().Be(KitchenOrderStatus.Completed);
        ticket.Invoking(t => t.Recall()).Should().Throw<DomainException>();
    }

    // FPG-KITCHEN (BD-04b): payment never confirms collection. The old CloseOnSettle (Ready -> Completed as SettledHandover) is gone: a
    // ticket that is not Ready cannot be picked up or handed over, and a Ready one only by Complete (waiter) or HandOver (counter).
    [Theory]
    [InlineData(KitchenOrderStatus.New)]
    [InlineData(KitchenOrderStatus.Accepted)]
    [InlineData(KitchenOrderStatus.Preparing)]
    public void ANotReadyTicket_CannotBePickedUpOrHandedOver(KitchenOrderStatus status)
    {
        var ticket = NewTicket(out _);
        if (status == KitchenOrderStatus.Accepted)
        {
            MakeLegacyAccepted(ticket);
        }

        if (status == KitchenOrderStatus.Preparing)
        {
            ticket.Start(5, Now);
        }

        ticket.Invoking(t => t.Complete(9, Now.AddMinutes(30))).Should().Throw<DomainException>();
        ticket.Invoking(t => t.HandOver(9, Now.AddMinutes(30))).Should().Throw<DomainException>();
        ticket.Status.Should().Be(status);
        ticket.CompletedAt.Should().BeNull();
        ticket.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void AKitchenTicketHasNoSettlementClose_OnlyPickupOrHandoverCompletesIt()
    {
        typeof(KitchenOrder).GetMethod("CloseOnSettle").Should().BeNull("payment never confirms physical food collection");
        var picked = NewTicket(out _);
        picked.Start(5, Now);
        picked.MarkReady(Now.AddMinutes(9));
        picked.Complete(9, Now.AddMinutes(30));
        var handed = NewTicket(out _);
        handed.Start(5, Now);
        handed.MarkReady(Now.AddMinutes(9));
        handed.HandOver(9, Now.AddMinutes(30));

        picked.PickupKind.Should().Be(PickupKind.WaiterPickup);
        handed.PickupKind.Should().Be(PickupKind.CounterHandover);
    }

    [Fact]
    public void ApplyKitchenStatus_DoesNotDemoteAPaidOrder()
    {
        var ticket = NewTicket(out _);
        var order = ticket.Order!;
        order.RequestBill(Now, allowBeforeReady: true);
        order.MarkBilled();
        order.MarkPaid();

        order.ApplyKitchenStatus(OrderStatus.Preparing, Now.AddMinutes(1)).Should().BeFalse();

        order.Status.Should().Be(OrderStatus.Paid);
    }

    // KIT-004: Completed used to mean "picked", "served in bulk" and "closed by payment" alike; the kind tells them apart.
    [Fact]
    public void Complete_RecordsWaiterPickup()
    {
        var ticket = NewTicket(out _);
        ticket.Start(5, Now);
        ticket.MarkReady(Now.AddMinutes(9));

        ticket.Complete(6, Now.AddMinutes(10));

        ticket.PickupKind.Should().Be(PickupKind.WaiterPickup);
        ticket.CompletedBy.Should().Be(6);
    }

    [Fact]
    public void Complete_CanRecordAManagerOverride()
    {
        var ticket = NewTicket(out _);
        ticket.Start(5, Now);
        ticket.MarkReady(Now.AddMinutes(9));

        ticket.Complete(2, Now.AddMinutes(10), PickupKind.ManagerOverride);

        ticket.PickupKind.Should().Be(PickupKind.ManagerOverride);
    }

    [Fact]
    public void HandOver_RecordsCounterHandover_OnlyFromReady()
    {
        var ticket = NewTicket(out _);
        ticket.Start(5, Now);
        ticket.Invoking(t => t.HandOver(7, Now)).Should().Throw<DomainException>();
        ticket.MarkReady(Now.AddMinutes(9));

        ticket.HandOver(7, Now.AddMinutes(10));

        ticket.Status.Should().Be(KitchenOrderStatus.Completed);
        ticket.PickupKind.Should().Be(PickupKind.CounterHandover);
        ticket.CompletedBy.Should().Be(7);
    }

    [Fact]
    public void ATicketThatWasNeverCompleted_HasNoPickupKind()
    {
        var ticket = NewTicket(out _);
        ticket.Start(5, Now);

        ticket.PickupKind.Should().BeNull();
    }

    [Fact]
    public void CancellingTheLastOpenItem_CancelsTheTicket()
    {
        var ticket = NewTicket(out var items);

        ticket.CancelItem(items[0].Id, Now).Should().BeFalse();
        ticket.Status.Should().Be(KitchenOrderStatus.New);
        ticket.CancelItem(items[1].Id, Now).Should().BeTrue();

        ticket.Status.Should().Be(KitchenOrderStatus.Cancelled);
        ticket.CancelledAt.Should().Be(Now);
    }

    // Reproduces a row written before Accept started preparation (the persisted value 2 still exists).
    private static void MakeLegacyAccepted(KitchenOrder ticket)
    {
        typeof(KitchenOrder).GetProperty(nameof(KitchenOrder.Status))!.SetValue(ticket, KitchenOrderStatus.Accepted);
        typeof(KitchenOrder).GetProperty(nameof(KitchenOrder.AcceptedAt))!.SetValue(ticket, Now);
        typeof(KitchenOrder).GetProperty(nameof(KitchenOrder.AcceptedBy))!.SetValue(ticket, 5);
    }

    private static KitchenOrder NewTicket(out List<OrderItem> items)
    {
        var table = new Table("T05", null, 1, 4) { Id = 5 };
        var order = new Order(table, 3, 2, null);
        items = new List<OrderItem>
        {
            new(1, "Biryani", 260m, 1, null, null, 5m, 1, Array.Empty<OrderItemModifier>()) { Id = 11 },
            new(2, "Naan", 50m, 2, null, null, 5m, 1, Array.Empty<OrderItemModifier>()) { Id = 12 },
        };
        order.ReplaceDraftItems(items);
        order.Submit(Now);
        return new KitchenOrder(order, 1, 1, "1001-1", items);
    }
}

public class OrderStatusDerivationTests
{
    [Theory]
    [InlineData(OrderStatus.Submitted, KitchenOrderStatus.New)]
    [InlineData(OrderStatus.Accepted, KitchenOrderStatus.Accepted, KitchenOrderStatus.New)]
    [InlineData(OrderStatus.Preparing, KitchenOrderStatus.Preparing, KitchenOrderStatus.Accepted, KitchenOrderStatus.New)]
    [InlineData(OrderStatus.Submitted, KitchenOrderStatus.Ready, KitchenOrderStatus.New)]
    [InlineData(OrderStatus.Preparing, KitchenOrderStatus.Ready, KitchenOrderStatus.Preparing)]
    [InlineData(OrderStatus.Ready, KitchenOrderStatus.Ready, KitchenOrderStatus.Completed)]
    [InlineData(OrderStatus.Served, KitchenOrderStatus.Completed, KitchenOrderStatus.Completed, KitchenOrderStatus.Cancelled)]
    [InlineData(OrderStatus.Submitted, KitchenOrderStatus.Completed, KitchenOrderStatus.New)]
    public void Derive_FollowsTheDocumentedRules(OrderStatus expected, params KitchenOrderStatus[] tickets)
    {
        OrderStatusDeriver.Derive(tickets).Should().Be(expected);
    }

    [Fact]
    public void Derive_LeavesTheStatusAlone_WhenEveryTicketWasCancelled()
    {
        OrderStatusDeriver.Derive(new[] { KitchenOrderStatus.Cancelled }).Should().BeNull();
    }

    [Fact]
    public void AddingABatchAfterServed_ReopensTheOrderForTheKitchen()
    {
        var table = new Table("T05", null, 1, 4) { Id = 5 };
        var order = new Order(table, 3, 2, null);
        order.ReplaceDraftItems(new[] { new OrderItem(1, "Biryani", 260m, 1, null, null, 5m, 1, Array.Empty<OrderItemModifier>()) });
        order.Submit(DateTime.UtcNow);
        order.ApplyKitchenStatus(OrderStatus.Served, DateTime.UtcNow).Should().BeTrue();
        order.ServedAt.Should().NotBeNull();

        var derived = OrderStatusDeriver.Derive(new[] { KitchenOrderStatus.Completed, KitchenOrderStatus.New });
        order.ApplyKitchenStatus(derived!.Value, DateTime.UtcNow);

        order.Status.Should().Be(OrderStatus.Submitted);
        order.ServedAt.Should().BeNull();
    }

    [Fact]
    public void Table_ShowsReady_WhileAnyTicketIsReady_AndOccupiedOnceServed()
    {
        var table = new Table("T05", null, 1, 4) { Id = 5 };
        var now = DateTime.UtcNow;

        TableOccupancy.Apply(table, new[] { new GroupState(1, OrderStatus.Submitted, 2, now, AnyTicketReady: true) }, 2, now);
        table.Status.Should().Be(TableStatus.Ready);
        TableOccupancy.Apply(table, new[] { new GroupState(1, OrderStatus.Preparing, 2, now, AnyTicketReady: false) }, 2, now);
        table.Status.Should().Be(TableStatus.Preparing);
        TableOccupancy.Apply(table, new[] { new GroupState(1, OrderStatus.Served, 2, now, AnyTicketReady: false) }, 2, now);
        table.Status.Should().Be(TableStatus.Occupied);
    }
}
