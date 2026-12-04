using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 5 Task 3 (FLR-005, MT1, MT2, MT4): ten guests on T01 (4 chairs) + T02 (6 chairs) are one order whose chairs sit on both tables;
// opening T02 leads to that order, a second order is never started, and a chair is named by its table: "T02-C1".
public class JoinedTableOrderTests : FloorGroupTestBase
{
    public JoinedTableOrderTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // T01 with 4 chairs, T02 with 6, T03 alone with 4; T01 and T02 joined, T01 leading.
    private async Task<Venue> JoinedVenueAsync()
    {
        var v = await VenueAsync(3);
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var t2 = await TableAsync(v.Tables[1]);
        var resized = await SendAsync(new UpdateTableCommand(t2.Id, new UpdateTableRequest
        {
            Code = t2.Code, SectionId = t2.SectionId, Capacity = 6, RowVersion = RowVersions.Encode(t2.RowVersion),
        }));
        resized.IsSuccess.Should().BeTrue(resized.Error?.Message);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }))).IsSuccess.Should().BeTrue();
        return v;
    }

    private Task<List<OrderChairRow>> ChairRowsAsync(int orderId) =>
        QueryAsync(db => db.OrderChairs.AsNoTracking().Where(oc => oc.OrderId == orderId && oc.IsActive)
            .OrderBy(oc => oc.Chair!.Table!.Code).ThenBy(oc => oc.Chair!.Number)
            .Select(oc => new OrderChairRow(oc.Chair!.Table!.Code, oc.Chair.Number, oc.ChairId, oc.Chair.Status))
            .ToListAsync());

    private sealed record OrderChairRow(string Table, int Number, int ChairId, ChairStatus Status);

    private Task<HotelPOS.Application.Common.Results.Result<OrderDetailDto>> CreateAsync(Venue v, int tableId, int guests, bool submit, IReadOnlyList<ChairRef>? refs = null, int[]? numbers = null, int[]? ids = null)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        return SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = guests,
            ChairRefs = refs ?? Array.Empty<ChairRef>(),
            ChairNumbers = numbers ?? Array.Empty<int>(),
            ChairIds = ids ?? Array.Empty<int>(),
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            Submit = submit,
        }));
    }

    [Fact]
    public async Task TenGuests_T01FourPlusT02Six_OneOrderWithChairsOnBothTables()
    {
        var v = await JoinedVenueAsync();

        var order = await CreateAsync(v, v.Tables[0], guests: 10, submit: true);

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        var chairs = await ChairRowsAsync(order.Value.Id);
        chairs.Should().HaveCount(10);
        chairs.Count(c => c.Table == "T01").Should().Be(4);
        chairs.Count(c => c.Table == "T02").Should().Be(6);
        chairs.Should().OnlyContain(c => c.Status == ChairStatus.Occupied);
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(1, "one visit, one order");
        var group = await QueryAsync(db => db.TableGroups.AsNoTracking().SingleAsync());
        group.PrimaryOrderId.Should().Be(order.Value.Id);
        (await QueryAsync(db => db.Orders.AsNoTracking().Where(o => o.Id == order.Value.Id).Select(o => o.TableGroupId).SingleAsync())).Should().Be(group.Id);
        order.Value.ChairLabels.Should().HaveCount(10).And.Contain("T01-C1").And.Contain("T02-C6");
        var tableOne = await TableAsync(v.Tables[0]);
        var tableTwo = await TableAsync(v.Tables[1]);
        tableOne.Chairs.Count(c => c.Status == ChairStatus.Occupied).Should().Be(4, "T01 shows its own four");
        tableTwo.Chairs.Count(c => c.Status == ChairStatus.Occupied).Should().Be(6, "T02 shows its own six");
    }

    [Fact]
    public async Task OpeningMemberTable_ReturnsThePrimaryOrder_AndNeverStartsASecondOne()
    {
        var v = await JoinedVenueAsync();
        var order = (await CreateAsync(v, v.Tables[0], guests: 6, submit: true)).Value;

        var detail = await SendAsync(new GetTableQuery(v.Tables[1]));
        var again = await CreateAsync(v, v.Tables[1], guests: 2, submit: true);

        detail.IsSuccess.Should().BeTrue();
        detail.Value.Table.CurrentOrderId.Should().Be(order.Id, "opening T02 leads to the order of the party");
        detail.Value.CurrentOrder.Should().NotBeNull();
        detail.Value.CurrentOrder!.OrderId.Should().Be(order.Id);
        again.IsFailure.Should().BeTrue();
        again.Error!.Code.Should().Be(ErrorCodes.TableNotAvailable);
        again.Error.Data.Should().BeOfType<OrderSummaryDto>().Which.Id.Should().Be(order.Id, "the refusal points at the party's order");
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task OpeningMemberTable_OfAnotherWaitersParty_DoesNotRevealTheOrder_ToAWaiter_ButAManagerSeesIt()
    {
        var v = await JoinedVenueAsync();
        var order = (await CreateAsync(v, v.Tables[0], guests: 6, submit: true)).Value;
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;

        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);
        var asOtherWaiter = await SendAsync(new GetTableQuery(v.Tables[1]));
        AsManager(v);
        var asManager = await SendAsync(new GetTableQuery(v.Tables[1]));

        asOtherWaiter.Value.Table.CurrentOrderId.Should().BeNull();
        asOtherWaiter.Value.CurrentOrder.Should().BeNull();
        asManager.Value.Table.CurrentOrderId.Should().Be(order.Id);
    }

    [Fact]
    public async Task ChairOneOnT01AndChairOneOnT02_AreDistinct()
    {
        var v = await JoinedVenueAsync();

        var order = await CreateAsync(v, v.Tables[0], guests: 2, submit: false, refs: new[] { new ChairRef("T01", 1), new ChairRef("T02", 1) });

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        var chairs = await ChairRowsAsync(order.Value.Id);
        chairs.Select(c => (c.Table, c.Number)).Should().Equal(("T01", 1), ("T02", 1));
        chairs.Select(c => c.ChairId).Should().OnlyHaveUniqueItems();
        (await TableAsync(v.Tables[1])).Chairs.Single(c => c.Number == 1).Status.Should().Be(ChairStatus.Occupied);
        (await TableAsync(v.Tables[1])).Chairs.Count(c => c.Status == ChairStatus.Occupied).Should().Be(1);
    }

    [Fact]
    public async Task ChairOfATableOutsideTheGroup_IsRefused_ByReferenceAndById()
    {
        var v = await JoinedVenueAsync();
        var foreignChairId = await ChairIdAsync(v.Tables[2], 1);

        var byRef = await CreateAsync(v, v.Tables[0], guests: 1, submit: false, refs: new[] { new ChairRef("T03", 1) });
        var byId = await CreateAsync(v, v.Tables[0], guests: 1, submit: false, ids: new[] { foreignChairId });
        var unknown = await CreateAsync(v, v.Tables[0], guests: 1, submit: false, refs: new[] { new ChairRef("T02", 9) });

        byRef.IsFailure.Should().BeTrue();
        byRef.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        byRef.Error.Message.Should().Contain("T03");
        byId.IsFailure.Should().BeTrue();
        byId.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        unknown.IsFailure.Should().BeTrue();
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(0);
        (await ChairStatusesAsync(v.Tables[2])).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public async Task BareChairNumbers_StillMeanTheOrdersOwnTable()
    {
        var v = await JoinedVenueAsync();

        var order = await CreateAsync(v, v.Tables[0], guests: 2, submit: false, numbers: new[] { 2, 3 });

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        (await ChairRowsAsync(order.Value.Id)).Select(c => (c.Table, c.Number)).Should().Equal(("T01", 2), ("T01", 3));
    }

    [Fact]
    public async Task ChairsCanBeAddedLaterOnTheCompanion_AndReleasedAgain()
    {
        var v = await JoinedVenueAsync();
        var order = (await CreateAsync(v, v.Tables[0], guests: 1, submit: false, refs: new[] { new ChairRef("T01", 1) })).Value;
        var t2c3 = await ChairIdAsync(v.Tables[1], 3);

        var assigned = await SendAsync(new AssignOrderChairsCommand(order.Id, new AssignOrderChairsRequest { ChairRefs = new[] { new ChairRef("T02", 3) }, GuestCount = 2 }));

        assigned.IsSuccess.Should().BeTrue(assigned.Error?.Message);
        (await ChairRowsAsync(order.Id)).Select(c => (c.Table, c.Number)).Should().Equal(("T01", 1), ("T02", 3));

        var detail = await SendAsync(new GetOrderQuery(order.Id));
        var released = await SendAsync(new ChangeOrderChairsCommand(order.Id, Array.Empty<int>(), new[] { t2c3 }, ChairReleaseReason.Left, detail.Value.RowVersion));
        released.IsSuccess.Should().BeTrue(released.Error?.Message);
        (await TableAsync(v.Tables[1])).Chairs.Single(c => c.Number == 3).Status.Should().Be(ChairStatus.Free);
    }

    [Fact]
    public async Task ChairEvents_NameEachChairsOwnTable()
    {
        var v = await JoinedVenueAsync();
        Realtime.Reset();

        await CreateAsync(v, v.Tables[0], guests: 2, submit: false, refs: new[] { new ChairRef("T01", 2), new ChairRef("T02", 4) });

        var events = Realtime.Events.Where(e => e.EventName == HubEvents.ChairStatusChanged).Select(e => (ChairStatusChangedEvent)e.Payload).ToList();
        events.Should().HaveCount(2);
        events.Select(e => (e.TableCode, e.ChairNumber)).Should().BeEquivalentTo(new[] { ("T01", 2), ("T02", 4) });
    }

    [Fact]
    public async Task ACompanionThatHasAnOrderOfItsOwn_AnswersTableGroupHasSeparateOrder()
    {
        var v = await VenueAsync(2);
        await GroupAsync(v, v.Tables[1], new[] { 1 }, guests: 1, submit: false);
        // The state an upgraded database can be in: T02 was merged into T01 while it already had its own order.
        await QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync($"UPDATE \"Tables\" SET \"MergedIntoTableId\" = {v.Tables[0]} WHERE \"Id\" = {v.Tables[1]}");
            await db.Database.ExecuteSqlRawAsync(TableGroupBackfill.Sql);
            return 0;
        });

        var opened = await CreateAsync(v, v.Tables[1], guests: 1, submit: false, refs: new[] { new ChairRef("T02", 2) });

        opened.IsFailure.Should().BeTrue();
        opened.Error!.Code.Should().Be(ErrorCodes.TableGroupHasSeparateOrder);
    }

    [Fact]
    public async Task APrimaryThatAlreadyHasThePartyOrder_RefusesAnotherBillOnTheGroup()
    {
        var v = await JoinedVenueAsync();
        var order = (await CreateAsync(v, v.Tables[0], guests: 2, submit: false, refs: new[] { new ChairRef("T01", 1), new ChairRef("T02", 1) })).Value;

        var second = await CreateAsync(v, v.Tables[0], guests: 1, submit: false, refs: new[] { new ChairRef("T02", 2) });

        second.IsFailure.Should().BeTrue();
        second.Error!.Code.Should().Be(ErrorCodes.TableNotAvailable);
        second.Error.Data.Should().BeOfType<OrderSummaryDto>().Which.Id.Should().Be(order.Id);
    }

    [Fact]
    public async Task APartyThatDoesNotFitTheGroupChairs_IsRefused_AndNothingIsCreated()
    {
        var v = await JoinedVenueAsync();

        var tooMany = await CreateAsync(v, v.Tables[0], guests: 11, submit: false);

        tooMany.IsFailure.Should().BeTrue();
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(0);
    }
}
