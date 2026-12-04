using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Orders;

// Phase 19 wave A: ORD-006/ORD-007 corrections to a line already with the kitchen (Phase 8) and the order batch numbers they leave alone.
public class OrderItemAmendTests
{
    private static readonly DateTime Now = new(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ReduceQuantity_OnASentLine_ChangesTheLineTotal()
    {
        var (_, item) = SentOrder(quantity: 3);

        item.ReduceQuantity(2);

        item.Quantity.Should().Be(2);
        item.LineTotal.Should().Be(2 * 250m);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(0)]
    public void ReduceQuantity_RefusesSameMoreOrZero(int newQuantity)
    {
        var (_, item) = SentOrder(quantity: 3);

        item.Invoking(i => i.ReduceQuantity(newQuantity)).Should().Throw<DomainException>();
        item.Quantity.Should().Be(3);
    }

    [Fact]
    public void Amend_RefusesALineThatIsNotWithTheKitchen()
    {
        var draft = new OrderItem(1, "Biryani", 250m, 3, null, null, 5m, 1, Array.Empty<OrderItemModifier>());

        draft.Invoking(i => i.ReduceQuantity(1)).Should().Throw<DomainException>().Where(e => e.Code == HotelPOS.Contracts.Common.ErrorCodes.InvalidStateTransition);
        draft.Invoking(i => i.ChangeNotes("no onion")).Should().Throw<DomainException>();
        draft.Invoking(i => i.RemoveModifiers(new[] { 1 })).Should().Throw<DomainException>();
    }

    [Fact]
    public void ChangeNotes_TrimsAndClears()
    {
        var (_, item) = SentOrder(quantity: 1);

        item.ChangeNotes("  no onion ");
        item.Notes.Should().Be("no onion");

        item.ChangeNotes("   ");
        item.Notes.Should().BeNull();
    }

    [Fact]
    public void RemoveModifiers_TakesTheirPriceOffTheLine_AndReturnsTheNames()
    {
        var order = NewOrder();
        var item = new OrderItem(1, "Biryani", 250m, 2, null, null, 5m, 1, new[]
        {
            WithId(new OrderItemModifier(10, "Extra raita", 20m), 100),
            WithId(new OrderItemModifier(11, "Boiled egg", 15m), 101),
        });
        order.ReplaceDraftItems(new[] { item });
        order.Submit(Now);
        item.LineTotal.Should().Be((250m + 35m) * 2);

        var removed = item.RemoveModifiers(new[] { 100, 999 });

        removed.Should().Equal("Extra raita");
        item.Modifiers.Should().ContainSingle().Which.Name.Should().Be("Boiled egg");
        item.LineTotal.Should().Be((250m + 15m) * 2);
    }

    [Fact]
    public void CancelSent_ThenAmend_IsRefused_AndALaterBatchKeepsItsOwnNumber()
    {
        var (order, first) = SentOrder(quantity: 2);
        var second = new OrderItem(2, "Naan", 50m, 1, null, null, 5m, 1, Array.Empty<OrderItemModifier>());

        order.AppendBatch(new[] { second });

        first.BatchNumber.Should().Be(1);
        second.BatchNumber.Should().Be(2);
        order.CurrentBatch.Should().Be(2);

        first.CancelSent(3, "Guest left");
        first.Status.Should().Be(OrderItemStatus.Cancelled);
        first.Invoking(i => i.ReduceQuantity(1)).Should().Throw<DomainException>();
    }

    private static OrderItemModifier WithId(OrderItemModifier modifier, int id)
    {
        typeof(OrderItemModifier).GetProperty(nameof(OrderItemModifier.Id))!.SetValue(modifier, id);
        return modifier;
    }

    private static Order NewOrder() => new(new Table("T05", null, 1, 4) { Id = 5 }, waiterId: 3, guestCount: 2, notes: null);

    private static (Order Order, OrderItem Item) SentOrder(int quantity)
    {
        var order = NewOrder();
        var item = new OrderItem(1, "Biryani", 250m, quantity, null, null, 5m, 1, Array.Empty<OrderItemModifier>());
        order.ReplaceDraftItems(new[] { item });
        order.Submit(Now);
        return (order, item);
    }
}

// Phase 19 wave A: the idempotency keys an order remembers (Phase 6 AO3, used by Phase 7 retries).
public class OrderIdempotencyKeyTests
{
    [Fact]
    public void AnAppendKey_IsRemembered_AndANullKeyDoesNotForgetIt()
    {
        var order = new Order(new Table("T05", null, 1, 4) { Id = 5 }, waiterId: 3, guestCount: 2, notes: null);
        var key = Guid.NewGuid();
        order.WasAppendedWith(key).Should().BeFalse();

        order.RecordAppendKey(key);
        order.RecordAppendKey(null);

        order.WasAppendedWith(key).Should().BeTrue();
        order.WasAppendedWith(Guid.NewGuid()).Should().BeFalse();
    }

    [Fact]
    public void ACreationKey_IsStored_AndCanBeClearedByNull()
    {
        var order = new Order(new Table("T05", null, 1, 4) { Id = 5 }, waiterId: 3, guestCount: 2, notes: null);
        var key = Guid.NewGuid();

        order.RecordCreationKey(key);
        order.IdempotencyKey.Should().Be(key);

        order.RecordCreationKey(null);
        order.IdempotencyKey.Should().BeNull();
    }
}
