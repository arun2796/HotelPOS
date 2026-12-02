using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 4 Task 5 (FLR-003, FLR-008, FLR-011): chairs of a group change through one command that diffs the sets, a guest who
// leaves early frees only his chair, and moving a group honours ownership and the row version.
public class ChairChangeTests : FloorGroupTestBase
{
    public ChairChangeTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private Task<HotelPOS.Application.Common.Results.Result<HotelPOS.Contracts.Orders.OrderDetailDto>> ChangeAsync(
        int orderId, string rowVersion, int[] add, int[] remove, ChairReleaseReason reason = ChairReleaseReason.Moved) =>
        SendAsync(new ChangeOrderChairsCommand(orderId, add, remove, reason, rowVersion));

    // Every chair that is Occupied has exactly one active link, and every active link belongs to an in-use chair (FLR-003).
    private async Task AssertNoOrphansAsync(int tableId)
    {
        var chairs = await QueryAsync(db => db.Chairs.AsNoTracking().Where(c => c.TableId == tableId).ToListAsync());
        var links = await QueryAsync(db => db.OrderChairs.AsNoTracking().Where(oc => oc.IsActive && oc.Chair!.TableId == tableId).ToListAsync());
        foreach (var chair in chairs.Where(c => c.Status is ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated))
        {
            links.Count(l => l.ChairId == chair.Id).Should().Be(1, $"chair {chair.Number} is {chair.Status}");
        }

        foreach (var link in links)
        {
            chairs.Single(c => c.Id == link.ChairId).IsInUse.Should().BeTrue("an active link needs a chair that is in use");
        }
    }

    [Fact]
    public async Task ChangeChairs_OverlappingSet_LeavesNoOrphanOccupiedChair()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var (c1, c2, c3) = (await ChairIdAsync(tableId, 1), await ChairIdAsync(tableId, 2), await ChairIdAsync(tableId, 3));
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var changed = await ChangeAsync(a.Id, a.RowVersion, add: new[] { c2, c3 }, remove: new[] { c1 });

        changed.IsSuccess.Should().BeTrue(changed.Error?.Message);
        changed.Value.ChairNumbers.Should().Equal(2, 3);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free);
        var links = await LinksAsync(a.Id);
        links.Where(l => l.IsActive).Select(l => l.Chair!.Number).Should().Equal(2, 3);
        links.Single(l => l.Chair!.Number == 1).ReleaseReason.Should().Be(ChairReleaseReason.Moved);
        links.Count(l => l.Chair!.Number == 2).Should().Be(1, "the chair kept by both sets keeps its one link");
        await AssertNoOrphansAsync(tableId);
    }

    [Fact]
    public async Task CustomerLeavesEarly_ReleasesOneChair_GroupKeepsTheRest()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var c2 = await ChairIdAsync(tableId, 2);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var left = await ChangeAsync(a.Id, a.RowVersion, add: Array.Empty<int>(), remove: new[] { c2 }, ChairReleaseReason.Left);

        left.IsSuccess.Should().BeTrue(left.Error?.Message);
        left.Value.ChairNumbers.Should().Equal(1);
        left.Value.GuestCount.Should().Be(1, "one guest left");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free, ChairStatus.Free);
        (await LinksAsync(a.Id)).Single(l => l.Chair!.Number == 2).ReleaseReason.Should().Be(ChairReleaseReason.Left);
        (await TableAsync(tableId)).GuestCount.Should().Be(1);
        await AssertNoOrphansAsync(tableId);
    }

    [Fact]
    public async Task ALeftChair_GoesToCleaning_WhenTheRestaurantWantsSeatsWiped()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await SetSettingAsync(SettingKeys.FloorCleaningRequired, "true");
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        (await ChangeAsync(a.Id, a.RowVersion, Array.Empty<int>(), new[] { await ChairIdAsync(tableId, 2) }, ChairReleaseReason.Left)).IsSuccess.Should().BeTrue();

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Cleaning, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task AGroupMustKeepAtLeastOneChair()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await ChangeAsync(a.Id, a.RowVersion, Array.Empty<int>(), new[] { await ChairIdAsync(tableId, 1), await ChairIdAsync(tableId, 2) }, ChairReleaseReason.Left);

        result.IsFailure.Should().BeTrue();
        result.Error!.Message.Should().Contain("at least one chair");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task ChangeChairs_ToAChairAnotherGroupHolds_NamesTheChair_AndChangesNothing()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        await GroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await ChangeAsync(a.Id, a.RowVersion, add: new[] { await ChairIdAsync(tableId, 2) }, remove: new[] { await ChairIdAsync(tableId, 1) });

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.ChairConflict);
        result.Error.Message.Should().Contain("T01-C2");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
        await AssertNoOrphansAsync(tableId);
    }

    [Fact]
    public async Task ChangeChairs_WithAStaleRowVersion_Conflicts()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await ChangeAsync(a.Id, "AAAAAAAAAAA=", add: new[] { await ChairIdAsync(tableId, 3) }, remove: Array.Empty<int>());

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task AnotherWaiter_CannotChangeOrMoveMyGroup_ManagerCan()
    {
        var v = await VenueAsync(2);
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;
        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);

        var change = await ChangeAsync(a.Id, a.RowVersion, Array.Empty<int>(), new[] { await ChairIdAsync(v.Tables[0], 2) }, ChairReleaseReason.Left);
        var move = await SendAsync(new MoveOrderCommand(a.Id, new MoveOrderRequest { TargetTableId = v.Tables[1], RowVersion = a.RowVersion }));

        change.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        move.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        (await ChairStatusesAsync(v.Tables[0])).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);

        AsManager(v);
        var moved = await SendAsync(new MoveOrderCommand(a.Id, new MoveOrderRequest { TargetTableId = v.Tables[1], RowVersion = a.RowVersion }));
        moved.IsSuccess.Should().BeTrue(moved.Error?.Message);
        moved.Value.TableId.Should().Be(v.Tables[1]);
    }

    [Fact]
    public async Task MoveWithStaleRowVersion_Conflicts()
    {
        var v = await VenueAsync(2);
        var a = await GroupAsync(v, v.Tables[0], new[] { 1 }, guests: 1, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var move = await SendAsync(new MoveOrderCommand(a.Id, new MoveOrderRequest { TargetTableId = v.Tables[1], RowVersion = "AAAAAAAAAAA=" }));

        move.IsFailure.Should().BeTrue();
        move.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        (await ChairStatusesAsync(v.Tables[0])).Should().Equal(ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task MoveOrder_OnTheSameTable_IsRefused_NoChairIsOrphaned()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var move = await SendAsync(new MoveOrderCommand(a.Id, new MoveOrderRequest { TargetTableId = tableId, TargetChairNumbers = new[] { 2, 3 }, RowVersion = a.RowVersion }));

        move.IsFailure.Should().BeTrue();
        move.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        move.Error.Message.Should().Contain("change its chairs");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
        await AssertNoOrphansAsync(tableId);
    }

    [Fact]
    public async Task MoveOrder_ToAnotherTable_FreesTheOldChairs_AndTheGroupKeepsChairsThere()
    {
        var v = await VenueAsync(2);
        var (from, to) = (v.Tables[0], v.Tables[1]);
        var a = await GroupAsync(v, from, new[] { 1, 2 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var moved = await SendAsync(new MoveOrderCommand(a.Id, new MoveOrderRequest { TargetTableId = to, RowVersion = a.RowVersion }));

        moved.IsSuccess.Should().BeTrue(moved.Error?.Message);
        moved.Value.ChairNumbers.Should().Equal(new[] { 1, 2 }, "no chairs named: the group gets free chairs on the new table");
        (await ChairStatusesAsync(from)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await ChairStatusesAsync(to)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
        (await TableAsync(from)).Status.Should().Be(TableStatus.Available);
        (await LinksAsync(a.Id)).Where(l => !l.IsActive).Should().OnlyContain(l => l.ReleaseReason == ChairReleaseReason.Moved);
        await AssertNoOrphansAsync(from);
        await AssertNoOrphansAsync(to);
    }

    [Fact]
    public async Task SplitAndMerge_ByAnotherWaiter_AreForbidden()
    {
        var v = await VenueAsync(2);
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        var mine = await GroupAsync(v, v.Tables[1], new[] { 1 }, guests: 1, submit: true);
        await CookAsync(v, a.Id);
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;
        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);

        var split = await SendAsync(new SplitOrderCommand(a.Id, new SplitOrderRequest { Mode = SplitOrderMode.SelectedItems, SelectedItemIds = new[] { 1 } }));
        var merge = await SendAsync(new MergeOrdersCommand(new MergeOrdersRequest { TargetOrderId = mine.Id, SourceOrderId = a.Id }));

        split.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        merge.Error!.Code.Should().Be(ErrorCodes.Forbidden);
    }
}
