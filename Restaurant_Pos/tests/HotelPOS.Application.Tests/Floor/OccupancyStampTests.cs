using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Tests.Floor;

// Phase 6 Task 2 (DRF-005): a table says which party it is serving now, so a draft written for an earlier party is recognised.
public class OccupancyStampTests : FloorGroupTestBase
{
    public OccupancyStampTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<string> StampAsync(int tableId) =>
        (await SendAsync(new GetTableMapQuery(IncludeInactive: false))).Value.Sections.SelectMany(s => s.Tables).Single(t => t.Id == tableId).OccupancyStamp;

    [Fact]
    public async Task TheStamp_IsStableWhileTheTableIsOccupied_EvenWhenAnotherGroupSitsDown()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var free = await StampAsync(tableId);
        await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        var first = await StampAsync(tableId);

        Clock.Advance(TimeSpan.FromMinutes(10));
        await GroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: true);
        var second = await StampAsync(tableId);

        free.Should().NotBe(first, "somebody sat down");
        first.Should().StartWith("o");
        second.Should().Be(first, "a second group at an occupied table is not a new party for the first group's drafts");
    }

    [Fact]
    public async Task TheStamp_ChangesWhenThePartyLeaves_AndAgainWhenTheNextOneSits()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var beforeLunch = await StampAsync(tableId);
        var lunch = await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false);
        var duringLunch = await StampAsync(tableId);

        Clock.Advance(TimeSpan.FromHours(1));
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new CancelOrderCommand(lunch.Id, new CancelOrderRequest { Reason = "Guests left" }))).IsSuccess.Should().BeTrue();
        var afterLunch = await StampAsync(tableId);

        Clock.Advance(TimeSpan.FromHours(5));
        await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false);
        var dinner = await StampAsync(tableId);

        new[] { beforeLunch, duringLunch, afterLunch, dinner }.Should().OnlyHaveUniqueItems("a free table before lunch, lunch, free after lunch and dinner are four different moments");
        afterLunch.Should().StartWith("f");
        dinner.Should().StartWith("o");
    }
}
