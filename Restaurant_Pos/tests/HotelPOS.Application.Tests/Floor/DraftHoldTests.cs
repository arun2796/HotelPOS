using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 4 Task 6 (FLR-012, TC7, BD-02): an unsent draft holds its chairs and bill letter only for Floor.DraftHoldMinutes after the
// last change. An empty draft is cancelled, a draft with dishes keeps its order but gives the chairs up. A party that was seated
// with SeatParty has not ordered yet, so its empty draft is not an abandoned one.
public class DraftHoldTests : FloorGroupTestBase
{
    public DraftHoldTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<OrderDetailDto> LockChairsAsync(Venue v, int tableId, int[] chairs, bool withItems)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var created = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = chairs.Length,
            ChairNumbers = chairs,
            Items = withItems ? new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } } : Array.Empty<OrderItemInput>(),
            Submit = false,
        }));
        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        return created.Value;
    }

    private async Task<int> ExpireAsync()
    {
        var result = await SendAsync(new ExpireDraftHoldsCommand());
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    [Fact]
    public async Task AbandonedDraft_ReleasesChairsAfterTheHoldWindow()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var draft = await LockChairsAsync(v, tableId, new[] { 3, 4 }, withItems: false);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Occupied);
        (await LinksAsync(draft.Id)).Should().OnlyContain(l => l.HoldExpiresAtUtc == Clock.UtcNow.AddMinutes(20));

        Clock.Advance(TimeSpan.FromMinutes(19));
        (await ExpireAsync()).Should().Be(0, "the hold lasts 20 minutes");
        (await ChairStatusesAsync(tableId)).Should().Contain(ChairStatus.Occupied);

        Clock.Advance(TimeSpan.FromMinutes(2));
        (await ExpireAsync()).Should().Be(1);

        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await LinksAsync(draft.Id)).Should().OnlyContain(l => !l.IsActive && l.ReleaseReason == ChairReleaseReason.Expired && l.HoldExpiresAtUtc == null);
        var order = await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == draft.Id));
        order.Status.Should().Be(OrderStatus.Cancelled);
        order.CancelReason.Should().Contain("expired");
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Available);
        (await QueryAsync(db => db.AuditLogs.AsNoTracking().AnyAsync(a => a.Action == "Order.DraftHoldExpired" && a.EntityId == draft.Id.ToString()))).Should().BeTrue();
        Realtime.Events.Should().Contain(e => e.EventName == HubEvents.ChairStatusChanged);
    }

    [Fact]
    public async Task AbandonedDraftWithItems_KeepsTheOrder_ButGivesUpChairsAndBillLetter()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var draft = await LockChairsAsync(v, tableId, new[] { 1, 2 }, withItems: true);
        draft.BillLetter.Should().Be("A");

        Clock.Advance(TimeSpan.FromMinutes(21));
        (await ExpireAsync()).Should().Be(1);

        var order = await QueryAsync(db => db.Orders.AsNoTracking().Include(o => o.Items).SingleAsync(o => o.Id == draft.Id));
        order.Status.Should().Be(OrderStatus.Draft, "the waiter's cart is kept");
        order.Items.Should().HaveCount(1);
        order.BillLetter.Should().BeNull();
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await LinksAsync(draft.Id)).Should().OnlyContain(l => !l.IsActive && l.ReleaseReason == ChairReleaseReason.Expired);
    }

    [Fact]
    public async Task SendingAnExpiredDraft_TakesFreeChairsAgain_OrNamesTheOnesThatWentToSomeoneElse()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var draft = await LockChairsAsync(v, tableId, new[] { 1, 2 }, withItems: true);
        Clock.Advance(TimeSpan.FromMinutes(21));
        await ExpireAsync();

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var sent = await SendAsync(new SubmitOrderCommand(draft.Id));

        sent.IsSuccess.Should().BeTrue(sent.Error?.Message);
        sent.Value.ChairNumbers.Should().Equal(1, 2);
        sent.Value.BillLetter.Should().NotBeNull();
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
        (await LinksAsync(draft.Id)).Should().Contain(l => l.IsActive && l.HoldExpiresAtUtc == null, "a sent order holds its chairs for good");

        // A second draft whose chairs are taken meanwhile cannot be sent without them.
        var second = await LockChairsAsync(v, tableId, new[] { 3 }, withItems: true);
        Clock.Advance(TimeSpan.FromMinutes(21));
        await ExpireAsync();
        await GroupAsync(v, tableId, new[] { 3, 4 }, guests: 2, submit: false);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var late = await SendAsync(new SubmitOrderCommand(second.Id));
        late.IsFailure.Should().BeTrue();
        late.Error!.Code.Should().BeOneOf(ErrorCodes.ChairConflict, ErrorCodes.NotEnoughChairs);
    }

    [Fact]
    public async Task EveryChangeToTheDraft_RefreshesTheHold()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var draft = await LockChairsAsync(v, tableId, new[] { 1 }, withItems: true);

        Clock.Advance(TimeSpan.FromMinutes(15));
        var replaced = await SendAsync(new ReplaceOrderItemsCommand(draft.Id, new ReplaceOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 2 } },
            RowVersion = draft.RowVersion,
        }));
        replaced.IsSuccess.Should().BeTrue(replaced.Error?.Message);

        Clock.Advance(TimeSpan.FromMinutes(10));
        (await ExpireAsync()).Should().Be(0, "25 minutes after locking but only 10 after the last change");
        Clock.Advance(TimeSpan.FromMinutes(11));
        (await ExpireAsync()).Should().Be(1);
    }

    [Fact]
    public async Task SendingTheDraft_EndsTheHold()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var draft = await LockChairsAsync(v, tableId, new[] { 1, 2 }, withItems: true);

        var sent = await SendAsync(new SubmitOrderCommand(draft.Id));
        sent.IsSuccess.Should().BeTrue(sent.Error?.Message);

        (await LinksAsync(draft.Id)).Should().OnlyContain(l => l.IsActive && l.HoldExpiresAtUtc == null);
        Clock.Advance(TimeSpan.FromMinutes(120));
        (await ExpireAsync()).Should().Be(0);
        (await LinksAsync(draft.Id)).Should().OnlyContain(l => l.IsActive);
    }

    [Fact]
    public async Task ASeatedParty_IsNotAnAbandonedDraft_UntilItStartsOrdering()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var seated = await SendAsync(new SeatPartyCommand(tableId, new SeatPartyRequest { GuestCount = 2 }));
        seated.IsSuccess.Should().BeTrue(seated.Error?.Message);
        (await LinksAsync(seated.Value.Id)).Should().OnlyContain(l => l.HoldExpiresAtUtc == null);

        Clock.Advance(TimeSpan.FromMinutes(90));
        (await ExpireAsync()).Should().Be(0);
        (await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == seated.Value.Id))).Status.Should().Be(OrderStatus.Draft);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);

        // Once the host puts a dish into the draft it is an ordinary cart: it holds the chairs for the hold window.
        var replaced = await SendAsync(new ReplaceOrderItemsCommand(seated.Value.Id, new ReplaceOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            RowVersion = seated.Value.RowVersion,
        }));
        replaced.IsSuccess.Should().BeTrue(replaced.Error?.Message);
        (await LinksAsync(seated.Value.Id)).Should().OnlyContain(l => l.HoldExpiresAtUtc == Clock.UtcNow.AddMinutes(20));
    }

    [Fact]
    public async Task HoldWindow_FollowsTheSetting()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await SetSettingAsync(SettingKeys.FloorDraftHoldMinutes, "5");
        await LockChairsAsync(v, tableId, new[] { 1 }, withItems: false);

        Clock.Advance(TimeSpan.FromMinutes(4));
        (await ExpireAsync()).Should().Be(0);
        Clock.Advance(TimeSpan.FromMinutes(2));
        (await ExpireAsync()).Should().Be(1);
    }
}
