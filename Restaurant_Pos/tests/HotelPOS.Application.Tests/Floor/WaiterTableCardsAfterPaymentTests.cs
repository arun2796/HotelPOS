using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Tests.Floor;

// FPG wave 2 (BD-04b + BD-29): paying neither collects the food nor sends the party home. A waiter's table card stays until the food is
// picked up AND the party is marked Departed, so the waiter can still carry the food and release the chairs.
public class WaiterTableCardsAfterPaymentTests : FloorGroupTestBase
{
    public WaiterTableCardsAfterPaymentTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<WaiterTablesOverviewDto> CardsAsync(int waiterId, string name = "waiter1")
    {
        CurrentUser.SignIn(waiterId, name, Roles.Waiter);
        CurrentUser.DeviceId = null;
        var result = await SendAsync(new GetMyTablesQuery());
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    // Cooked (Ready) and billed and paid, but the waiter has not carried the food over.
    private async Task PayWithoutPickupAsync(Venue v, int orderId)
    {
        await CookAsync(v, orderId);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var bill = (await SendAsync(new RequestBillCommand(orderId))).Value;
        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
    }

    [Fact]
    public async Task PaidOrderWithReadyFoodStillOnThePass_KeepsItsCard_WithTheReadyItems_AndNoBillChip()
    {
        var v = await VenueAsync(1);
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        await PayWithoutPickupAsync(v, a.Id);

        var cards = await CardsAsync(v.Waiter);

        var card = cards.Tables.Should().ContainSingle().Subject;
        card.PrimaryOrderId.Should().Be(a.Id);
        card.PrimaryOrderStatus.Should().Be(OrderStatus.Paid);
        card.ReadyItemCount.Should().BeGreaterThan(0, "the food is Ready and waiting for pickup");
        card.ReadyTicketCount.Should().BeGreaterThan(0);
        card.HasBillRequested.Should().BeFalse("a settled bill is not a bill request");
        card.BillRequestStatus.Should().Be("None");
        cards.ReadyItemCount.Should().BeGreaterThan(0);
        cards.BillRequestedCount.Should().Be(0);
    }

    [Fact]
    public async Task PaidAndPickedUpParty_StillSeated_KeepsItsCard_UntilDeparted()
    {
        var v = await VenueAsync(1);
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id); // cooks, serves (food picked up) and pays

        var seated = await CardsAsync(v.Waiter);
        var card = seated.Tables.Should().ContainSingle("the party paid but still sits on its chairs (BD-29)").Subject;
        card.PrimaryOrderId.Should().Be(a.Id);
        card.ReadyItemCount.Should().Be(0);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        (await CardsAsync(v.Waiter)).Tables.Should().BeEmpty("the party left and the food was collected");
    }

    [Fact]
    public async Task PaidOrderWithFoodStillOut_ThenPickup_ThenDeparted_CardFollowsEachStep()
    {
        var v = await VenueAsync(1);
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        await PayWithoutPickupAsync(v, a.Id);

        (await CardsAsync(v.Waiter)).Tables.Single().ReadyItemCount.Should().BeGreaterThan(0);

        await ServeAsync(v, a.Id); // the waiter confirms pickup
        var afterPickup = (await CardsAsync(v.Waiter)).Tables.Should().ContainSingle("collected food but the party still sits").Subject;
        afterPickup.ReadyItemCount.Should().Be(0);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();
        (await CardsAsync(v.Waiter)).Tables.Should().BeEmpty();
    }

    [Fact]
    public async Task APaidOrdersCard_IsOnlyForItsOwnWaiter()
    {
        var v = await VenueAsync(1);
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        await PayWithoutPickupAsync(v, a.Id);
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;

        (await CardsAsync(other, "waiter2")).Tables.Should().BeEmpty();
        (await CardsAsync(v.Waiter)).Tables.Should().ContainSingle();
    }

    [Fact]
    public async Task APaidPartyBesideAnotherGroupStillBeingServed_ShowsOneCardWithBothOrders()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var b = await GroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: true);
        await PayWithoutPickupAsync(v, a.Id);

        var card = (await CardsAsync(v.Waiter)).Tables.Should().ContainSingle().Subject;

        card.ActiveOrderCount.Should().Be(2);
        card.PrimaryOrderId.Should().Be(b.Id, "the group still being served needs attention before the paid one waiting to leave");
        card.ReadyItemCount.Should().BeGreaterThan(0, "group A's paid food is still on the pass");
    }

    // The card opens the table; the paid party's chairs must lead the waiter to the paid order (Confirm pickup, Mark departed).
    [Fact]
    public async Task PaidSeatedChairs_OfTheOwnWaiter_LeadToThePaidOrder_OnTheTableMapAndTheTableDetail()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayWithoutPickupAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var map = (await SendAsync(new GetTableMapQuery(false))).Value;
        var detail = (await SendAsync(new GetTableQuery(tableId))).Value;

        foreach (var chairs in new[] { map.Sections.SelectMany(s => s.Tables).Single(t => t.Id == tableId).Chairs, detail.Table.Chairs })
        {
            var mine = chairs.Where(c => c.Number is 1 or 2).ToList();
            mine.Should().OnlyContain(c => c.Status == ChairStatus.PaidSeated && c.ActiveOrderId == a.Id && c.WaiterId == v.Waiter);
            ChairTapRouting.For(mine[0], currentOrderId: null).Kind.Should().Be(ChairTapKind.OpenGroup);
        }
    }

    [Fact]
    public async Task PaidSeatedChairs_AreMaskedFromAnotherWaiter_ButOpenForTheDesk()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayWithoutPickupAsync(v, a.Id);
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;

        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);
        var seen = (await SendAsync(new GetTableQuery(tableId))).Value.Table.Chairs.Where(c => c.Number is 1 or 2).ToList();
        seen.Should().OnlyContain(c => c.Status == ChairStatus.PaidSeated && c.ActiveOrderId == null && c.WaiterId == null);

        AsCashierA(v);
        var desk = (await SendAsync(new GetTableQuery(tableId))).Value.Table.Chairs.Where(c => c.Number is 1 or 2).ToList();
        desk.Should().OnlyContain(c => c.ActiveOrderId == a.Id);
    }
}
