using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Kitchen;

// Phase 19 wave A: domain rules added in Phase 8 (KIT-004/005/008/010, ORD-006/007, PRN-005) that had no test.
public class KitchenPhase8Tests
{
    private static readonly DateTime Now = new(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Recall_KeepsTheReasonAndCount_AndForgetsTheReadyStampAndTheReminder()
    {
        var ticket = NewTicket(out _);
        ticket.Start(5, Now);
        ticket.MarkReady(Now.AddMinutes(8));
        ticket.MarkUncollectedNotified(Now.AddMinutes(12));

        ticket.Recall("  Wrong sauce  ", Now.AddMinutes(13));

        ticket.Status.Should().Be(KitchenOrderStatus.Preparing);
        ticket.ReadyAt.Should().BeNull();
        ticket.UncollectedNotifiedAt.Should().BeNull("a recalled ticket starts a new Ready period");
        ticket.RecallCount.Should().Be(1);
        ticket.LastRecallReason.Should().Be("Wrong sauce");
        ticket.LastRecalledAt.Should().Be(Now.AddMinutes(13));
    }

    [Fact]
    public void Recall_TwiceCountsTwice_AndABlankReasonIsStoredAsNull()
    {
        var ticket = NewTicket(out _);
        ticket.Start(5, Now);
        ticket.MarkReady(Now.AddMinutes(5));
        ticket.Recall("Cold", Now.AddMinutes(6));
        ticket.MarkReady(Now.AddMinutes(9));

        ticket.Recall("   ", Now.AddMinutes(10));

        ticket.RecallCount.Should().Be(2);
        ticket.LastRecallReason.Should().BeNull();
    }

    [Theory]
    [InlineData(KitchenOrderStatus.New)]
    [InlineData(KitchenOrderStatus.Preparing)]
    [InlineData(KitchenOrderStatus.Completed)]
    public void Recall_OnlyFromReady_AndAFailedRecallChangesNothing(KitchenOrderStatus status)
    {
        var ticket = NewTicket(out _);
        if (status != KitchenOrderStatus.New)
        {
            ticket.Start(5, Now);
        }

        if (status == KitchenOrderStatus.Completed)
        {
            ticket.MarkReady(Now.AddMinutes(5));
            ticket.Complete(6, Now.AddMinutes(6));
        }

        ticket.Invoking(t => t.Recall("x", Now)).Should().Throw<DomainException>();
        ticket.RecallCount.Should().Be(0);
        ticket.Status.Should().Be(status);
    }

    [Fact]
    public void HandOver_RecordsWhoCollected_TrimmedOrNull_AndNeedsAReadyTicket()
    {
        var ticket = NewTicket(out _);
        ticket.Invoking(t => t.HandOver(9, Now, "Ravi")).Should().Throw<DomainException>("a ticket nobody cooked cannot be handed over");

        ticket.Start(5, Now);
        ticket.MarkReady(Now.AddMinutes(7));
        ticket.HandOver(9, Now.AddMinutes(8), "  Ravi (rider)  ");

        ticket.PickupKind.Should().Be(PickupKind.CounterHandover);
        ticket.CollectedBy.Should().Be("Ravi (rider)");
        ticket.CompletedBy.Should().Be(9);

        var other = NewTicket(out _);
        other.Start(5, Now);
        other.MarkReady(Now);
        other.HandOver(9, Now, "   ");
        other.CollectedBy.Should().BeNull();
    }

    [Fact]
    public void Complete_AsAWaiterPickupRecordsNoCollector()
    {
        var ticket = NewTicket(out _);
        ticket.Start(5, Now);
        ticket.MarkReady(Now);

        ticket.Complete(6, Now);

        ticket.PickupKind.Should().Be(PickupKind.WaiterPickup);
        ticket.CollectedBy.Should().BeNull();
    }

    [Fact]
    public void SnapshotHeader_KeepsTheLabelsTheTicketWasCreatedWith()
    {
        var ticket = NewTicket(out _);
        ticket.TableLabelAtCreate.Should().BeNull("rows before Phase 8 have no snapshot");

        ticket.SnapshotHeader("T05", "T05-C1, T05-C2", "Anita");

        ticket.TableLabelAtCreate.Should().Be("T05");
        ticket.ChairsLabelAtCreate.Should().Be("T05-C1, T05-C2");
        ticket.WaiterNameAtCreate.Should().Be("Anita");
    }

    [Fact]
    public void ReduceItemQuantity_FollowsTheOrderLine_AndRefusesZeroGrowthAndUnknownLines()
    {
        var ticket = NewTicket(out var items);
        var naan = items.Single(i => i.Id == 12);
        ticket.Items.Single(i => i.OrderItemId == naan.Id).Quantity.Should().Be(2);

        ticket.ReduceItemQuantity(naan.Id, 1);

        ticket.Items.Single(i => i.OrderItemId == naan.Id).Quantity.Should().Be(1);
        ticket.Invoking(t => t.ReduceItemQuantity(naan.Id, 1)).Should().Throw<DomainException>("not below the current quantity");
        ticket.Invoking(t => t.ReduceItemQuantity(naan.Id, 0)).Should().Throw<DomainException>();
        ticket.Invoking(t => t.ReduceItemQuantity(999, 1)).Should().Throw<DomainException>().WithMessage("*not on this ticket*");
    }

    [Fact]
    public void VoidTicket_CarriesOneAmendmentPerChangedLine_WithTheNamesAsTheyWere()
    {
        var ticket = NewTicket(out var items);
        ticket.Id = 77;
        ticket.PreparationStationId.Should().Be(1);
        var slip = new KitchenVoidTicket(ticket, "1001-1-A1", isCancel: false);

        var qty = slip.Add(new OrderItemSnapshot(items[1].Id, "Naan (Half)"), AmendKind.QtyReduce, 2, 1, null, null, "  Guest changed mind ", wasteRecorded: true, approvedBy: 4, userId: 3, Now);
        var note = slip.Add(new OrderItemSnapshot(items[0].Id, "Biryani"), AmendKind.NoteFix, 1, 1, "spicy", "mild", null, false, null, 3, Now);

        slip.KitchenOrderId.Should().Be(77);
        slip.PreparationStationId.Should().Be(1);
        slip.SlipNumber.Should().Be("1001-1-A1");
        slip.IsCancel.Should().BeFalse();
        slip.Amendments.Should().HaveCount(2);
        qty.ItemName.Should().Be("Naan (Half)");
        qty.Reason.Should().Be("Guest changed mind");
        qty.WasteRecorded.Should().BeTrue();
        qty.ApprovedBy.Should().Be(4);
        qty.CreatedBy.Should().Be(3);
        note.Reason.Should().BeNull("a blank reason is not stored");
        (note.OldNote, note.NewNote).Should().Be(("spicy", "mild"));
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
