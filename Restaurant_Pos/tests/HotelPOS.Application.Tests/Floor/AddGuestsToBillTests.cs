using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Client UAT 2026-12-09 (merged tables): more guests join a bill that exists. "Add guests" is one change of that order's chairs plus its guest count (same
// OrderId, same bill letter, no new order), on the table itself or on any table joined to it, refused clearly when the chairs are not free or
// the bill is already asked for. Their food then goes on the same order as another KOT and the single bill carries every line.
public class AddGuestsToBillTests : FloorGroupTestBase
{
    public AddGuestsToBillTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<OrderDetailDto> CurrentAsync(int orderId) => (await SendAsync(new GetOrderQuery(orderId))).Value;

    private async Task<Result<OrderDetailDto>> AddGuestsAsync(int orderId, IReadOnlyList<int> chairIds, int? guests)
    {
        var order = await CurrentAsync(orderId);
        return await SendAsync(new ChangeOrderChairsCommand(orderId, chairIds, Array.Empty<int>(), ChairReleaseReason.Moved, order.RowVersion, guests));
    }

    private Task<List<int>> OrderIdsOnTableAsync(int tableId) =>
        QueryAsync(db => db.Orders.AsNoTracking().Where(o => o.TableId == tableId).Select(o => o.Id).ToListAsync());

    private async Task SixSeaterAsync(Venue v, int tableId)
    {
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var t = await TableAsync(tableId);
        (await SendAsync(new UpdateTableCommand(t.Id, new UpdateTableRequest { Code = t.Code, SectionId = t.SectionId, Capacity = 6, RowVersion = RowVersions.Encode(t.RowVersion) }))).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task BillA_OnC1C2_TakesC3C4_SameOrder_FourGuests_NoBillB_AndNewFoodIsASecondKot()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var billA = await GroupAsync(v, table, new[] { 1, 2 }, guests: 2, submit: true);

        var added = await AddGuestsAsync(billA.Id, new[] { await ChairIdAsync(table, 3), await ChairIdAsync(table, 4) }, guests: 4);

        added.IsSuccess.Should().BeTrue(added.Error?.Message);
        added.Value.Id.Should().Be(billA.Id);
        added.Value.BillLetter.Should().Be(billA.BillLetter);
        added.Value.GuestCount.Should().Be(4);
        added.Value.Chairs.Where(c => c.IsActive).Select(c => c.ChairNumber).OrderBy(n => n).Should().Equal(1, 2, 3, 4);
        (await OrderIdsOnTableAsync(table)).Should().Equal(new[] { billA.Id }, "selecting Bill A never creates Bill B");
        (await ChairStatusesAsync(table)).Should().OnlyContain(s => s == ChairStatus.Occupied);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var more = await SendAsync(new AppendOrderItemsCommand(billA.Id, new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 2 } } }, Guid.NewGuid()));
        more.IsSuccess.Should().BeTrue(more.Error?.Message);
        more.Value.Id.Should().Be(billA.Id);
        more.Value.Tickets.Should().HaveCount(2, "the first KOT and one more for the new guests' food");
        more.Value.Items.Sum(i => i.Quantity).Should().Be(3);
    }

    // Client UAT 2026-12-16: Quick Action holds T01's four chairs (a Draft, no food yet); Merge table (the command the phone sends for the
    // order's own table) joins the six-seat T02 before the first KOT; Add guests then puts six more on Bill A. The My orders card names both tables.
    [Fact]
    public async Task HeldDraft_MergeBeforeFood_AddSixGuests_OneOrderOfTen_AndTheOrdersListNamesBothTables()
    {
        var v = await VenueAsync(3);
        await SixSeaterAsync(v, v.Tables[1]);
        var held = await GroupAsync(v, v.Tables[0], new[] { 1, 2, 3, 4 }, guests: 4, submit: false);
        held.Status.Should().Be(OrderStatus.Draft);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var merged = await SendAsync(new MergeTablesCommand(v.Tables[0], new MergeTablesRequest { CompanionTableId = v.Tables[1] }));
        merged.IsSuccess.Should().BeTrue(merged.Error?.Message);

        var again = await SendAsync(new MergeTablesCommand(v.Tables[2], new MergeTablesRequest { CompanionTableId = v.Tables[1] }));
        again.IsSuccess.Should().BeFalse("a second device merging the same table loses cleanly");

        var t2Chairs = (await TableAsync(v.Tables[1])).Chairs.OrderBy(c => c.Number).Select(c => c.Id).ToList();
        var added = await AddGuestsAsync(held.Id, t2Chairs, guests: 10);
        added.IsSuccess.Should().BeTrue(added.Error?.Message);
        (added.Value.Id, added.Value.BillLetter, added.Value.GuestCount, added.Value.Status).Should().Be((held.Id, held.BillLetter, 10, OrderStatus.Draft));
        added.Value.SeatingLabel.Should().Be("Tables T01 + T02 - Bill A - Chairs T01: 1-4; T02: 1-6");

        var card = (await SendAsync(new ListActiveOrdersQuery())).Value.Single(o => o.Id == held.Id);
        card.SeatingLabel.Should().Be("Tables T01 + T02 - Bill A - Chairs T01: 1-4; T02: 1-6", "the My orders card never folds T01-C1 and T02-C1 into one chair");
        card.ChairRefs.Should().HaveCount(10).And.OnlyHaveUniqueItems();
        (await QueryAsync(db => db.Orders.CountAsync(o => o.TableId == v.Tables[1]))).Should().Be(0, "the merged table has no order of its own");
    }

    [Fact]
    public async Task JoinedTables_FourGuestOrderOnT01_TakesSixChairsOfT02_TenGuests_OneOrder_OneCombinedBill()
    {
        var v = await VenueAsync(2);
        await SixSeaterAsync(v, v.Tables[1]);
        var order = await GroupAsync(v, v.Tables[0], new[] { 1, 2, 3, 4 }, guests: 4, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(v.Tables[1])).Should().OnlyContain(s => s == ChairStatus.Free, "joining a table never occupies its chairs");
        var joinedTile = (await SendAsync(new HotelPOS.Application.Features.Floor.Queries.GetTableMapQuery(IncludeInactive: false))).Value.Sections.SelectMany(s => s.Tables).Single(t => t.Id == v.Tables[1]);
        (joinedTile.GuestCount, joinedTile.OccupiedChairCount).Should().Be((null, 0), "nobody sits on T02 yet: its tile shows seats, not the party size");

        var t2Chairs = (await TableAsync(v.Tables[1])).Chairs.OrderBy(c => c.Number).Select(c => c.Id).ToList();
        var added = await AddGuestsAsync(order.Id, t2Chairs, guests: 10);

        added.IsSuccess.Should().BeTrue(added.Error?.Message);
        added.Value.Id.Should().Be(order.Id);
        added.Value.GuestCount.Should().Be(10);
        var links = await LinksAsync(order.Id);
        links.Where(l => l.IsActive).Should().HaveCount(10);
        links.Where(l => l.IsActive).Select(l => l.ChairId).Should().OnlyHaveUniqueItems("T01-C1 and T02-C1 are two physical chairs");
        links.Count(l => l.IsActive && l.Chair!.TableId == v.Tables[1]).Should().Be(6);
        (await TableAsync(v.Tables[1])).Chairs.Should().OnlyContain(c => c.Status == ChairStatus.Occupied);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 6 } } }, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        await CookAsync(v, order.Id);
        await ServeAsync(v, order.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var bill = await SendAsync(new RequestBillCommand(order.Id));

        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        bill.Value.Items.Sum(i => i.Quantity).Should().Be(7, "one combined bill: the first dish and the six added, nothing lost or doubled");
        bill.Value.SeatingLabel.Should().Be("Tables T01 + T02 - Bill A - Chairs T01: 1-4; T02: 1-6", "both physical tables and their own chairs are on the bill");
        (await QueryAsync(db => db.Bills.AsNoTracking().Where(b => b.OrderId == order.Id).Select(b => b.ChairNumbersCsv).SingleAsync())).Should().Be("T01:1,2,3,4;T02:1,2,3,4,5,6");
        (await CurrentAsync(order.Id)).SeatingLabel.Should().Be("Tables T01 + T02 - Bill A - Chairs T01: 1-4; T02: 1-6");
        var kots = await QueryAsync(db => db.KitchenOrders.AsNoTracking().Where(k => k.OrderId == order.Id).OrderBy(k => k.BatchNumber).Select(k => k.ChairsLabelAtCreate).ToListAsync());
        kots.Should().Equal(new[] { "1,2,3,4", "T01:1,2,3,4;T02:1,2,3,4,5,6" }, "the first KOT was for T01 alone; the one after the guests joined names both tables");
        (await QueryAsync(db => db.Bills.CountAsync(b => b.OrderId == order.Id))).Should().Be(1);
        (await QueryAsync(db => db.Orders.CountAsync(o => o.TableId == v.Tables[1]))).Should().Be(0, "the companion has no order of its own");
    }

    [Fact]
    public async Task WithoutAGuestCount_ThePartyIsAtLeastOnePerChair_AndAGuestCountBelowTheChairsIsRefused()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var order = await GroupAsync(v, table, new[] { 1 }, guests: 1, submit: false);

        var implicitAdd = await AddGuestsAsync(order.Id, new[] { await ChairIdAsync(table, 2) }, guests: null);
        implicitAdd.IsSuccess.Should().BeTrue(implicitAdd.Error?.Message);
        implicitAdd.Value.GuestCount.Should().Be(2);

        var tooFew = await AddGuestsAsync(order.Id, new[] { await ChairIdAsync(table, 3) }, guests: 2);
        tooFew.IsFailure.Should().BeTrue();
        tooFew.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        (await CurrentAsync(order.Id)).Chairs.Count(c => c.IsActive).Should().Be(2, "a refused change leaves the chairs as they were");
        (await ChairStatusesAsync(table))[2].Should().Be(ChairStatus.Free);
    }

    [Fact]
    public async Task ChairsOfAnotherBill_AReservedOrCleaningChair_OrATableOutsideTheGroup_AreRefused_AndNothingChanges()
    {
        var v = await VenueAsync(2);
        var table = v.Tables[0];
        var billA = await GroupAsync(v, table, new[] { 1 }, guests: 1, submit: true);
        await GroupAsync(v, table, new[] { 2 }, guests: 1, submit: true);

        var taken = await AddGuestsAsync(billA.Id, new[] { await ChairIdAsync(table, 2) }, guests: 2);
        taken.Error!.Code.Should().Be(ErrorCodes.ChairConflict);
        taken.Error.Message.Should().Contain("T01-C2");

        var elsewhere = await AddGuestsAsync(billA.Id, new[] { await ChairIdAsync(v.Tables[1], 1) }, guests: 2);
        elsewhere.Error!.Code.Should().Be(ErrorCodes.ValidationError, "T02 is not joined to T01");

        await QueryAsync(async db =>
        {
            var chair = await db.Chairs.SingleAsync(c => c.TableId == table && c.Number == 3);
            chair.MarkCleaning();
            return await db.SaveChangesAsync();
        });
        var cleaning = await AddGuestsAsync(billA.Id, new[] { await ChairIdAsync(table, 3) }, guests: 2);
        cleaning.IsFailure.Should().BeTrue();
        cleaning.Error!.Message.Should().Contain("being cleaned");

        var after = await CurrentAsync(billA.Id);
        (after.GuestCount, after.Chairs.Count(c => c.IsActive)).Should().Be((1, 1));
    }

    [Fact]
    public async Task AtTheBill_AddingGuestsIsRefused_UntilTheBillRequestIsWithdrawn()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var order = await GroupAsync(v, table, new[] { 1, 2 }, guests: 2, submit: true);
        await CookAsync(v, order.Id);
        await ServeAsync(v, order.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new RequestBillCommand(order.Id))).IsSuccess.Should().BeTrue();

        var refused = await AddGuestsAsync(order.Id, new[] { await ChairIdAsync(table, 3) }, guests: 3);

        refused.IsFailure.Should().BeTrue();
        refused.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        refused.Error.Message.Should().Contain("Withdraw the bill request");
        (await ChairStatusesAsync(table))[2].Should().Be(ChairStatus.Free);
        (await CurrentAsync(order.Id)).GuestCount.Should().Be(2);
    }

    [Fact]
    public async Task AStaleRowVersion_IsAConflict_NotASilentChange()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var order = await GroupAsync(v, table, new[] { 1 }, guests: 1, submit: true);
        var seen = order.RowVersion;
        (await AddGuestsAsync(order.Id, new[] { await ChairIdAsync(table, 2) }, guests: 2)).IsSuccess.Should().BeTrue();

        var stale = await SendAsync(new ChangeOrderChairsCommand(order.Id, new[] { await ChairIdAsync(table, 3) }, Array.Empty<int>(), ChairReleaseReason.Moved, seen, 3));

        stale.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        (await CurrentAsync(order.Id)).GuestCount.Should().Be(2);
    }

    [Fact]
    public async Task TwoTerminals_AddTheSameFreeChairToTwoBillsAtOnce_OneWins_TheOtherIsToldWhichChair()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var billA = await GroupAsync(v, table, new[] { 1 }, guests: 1, submit: true);
        var billB = await GroupAsync(v, table, new[] { 2 }, guests: 1, submit: true);
        var c3 = await ChairIdAsync(table, 3);
        var versions = (A: (await CurrentAsync(billA.Id)).RowVersion, B: (await CurrentAsync(billB.Id)).RowVersion);

        var gate = new TaskCompletionSource();
        var a = Task.Run(async () =>
        {
            await gate.Task;
            CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
            return await SendAsync(new ChangeOrderChairsCommand(billA.Id, new[] { c3 }, Array.Empty<int>(), ChairReleaseReason.Moved, versions.A, 2));
        });
        var b = Task.Run(async () =>
        {
            await gate.Task;
            CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
            return await SendAsync(new ChangeOrderChairsCommand(billB.Id, new[] { c3 }, Array.Empty<int>(), ChairReleaseReason.Moved, versions.B, 2));
        });
        gate.SetResult();
        var results = await Task.WhenAll(a, b);

        results.Count(r => r.IsSuccess).Should().Be(1);
        var loser = results.Single(r => r.IsFailure).Error!;
        loser.Code.Should().Be(ErrorCodes.ChairConflict);
        loser.Message.Should().Contain("T01-C3");
        (await QueryAsync(db => db.OrderChairs.CountAsync(oc => oc.ChairId == c3 && oc.IsActive))).Should().Be(1);
    }

    [Fact]
    public async Task AfterPayment_TheWholePartyStaysPaidSeated_AndDepartureFreesEveryChairOfIt_OnBothTables()
    {
        var v = await VenueAsync(3);
        await SixSeaterAsync(v, v.Tables[1]);
        var order = await GroupAsync(v, v.Tables[0], new[] { 1, 2, 3, 4 }, guests: 4, submit: true);
        var bystander = await GroupAsync(v, v.Tables[2], new[] { 1 }, guests: 1, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }))).IsSuccess.Should().BeTrue();
        var t2 = (await TableAsync(v.Tables[1])).Chairs.OrderBy(c => c.Number).Take(4).Select(c => c.Id).ToList();
        (await AddGuestsAsync(order.Id, t2, guests: 8)).IsSuccess.Should().BeTrue();

        await PayAsync(v, order.Id);
        (await ChairStatusesAsync(v.Tables[1])).Count(s => s == ChairStatus.PaidSeated).Should().Be(4);
        (await ChairStatusesAsync(v.Tables[0])).Should().OnlyContain(s => s == ChairStatus.PaidSeated);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(order.Id))).IsSuccess.Should().BeTrue();

        (await ChairStatusesAsync(v.Tables[0])).Should().NotContain(s => s == ChairStatus.PaidSeated || s == ChairStatus.Occupied);
        (await ChairStatusesAsync(v.Tables[1])).Should().NotContain(s => s == ChairStatus.PaidSeated || s == ChairStatus.Occupied);
        (await LinksAsync(order.Id)).Should().OnlyContain(l => !l.IsActive);
        (await LinksAsync(bystander.Id)).Should().ContainSingle(l => l.IsActive, "the other customers are not touched");
    }
}
