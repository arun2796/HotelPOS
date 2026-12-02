using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 5 Task 6 (MT3, MT8): joined tables stay two tables on the map: each with its own capacity and occupied count, linked by a group
// badge, the shared order named on both and its amount counted once; guests still seated stop an unmerge.
public class JoinedTableFloorTests : FloorGroupTestBase
{
    public JoinedTableFloorTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<(Venue V, OrderDetailDto Order)> JoinedPartyAsync(int guests = 10)
    {
        var v = await VenueAsync(3);
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var t2 = await TableAsync(v.Tables[1]);
        (await SendAsync(new UpdateTableCommand(t2.Id, new UpdateTableRequest { Code = t2.Code, SectionId = t2.SectionId, Capacity = 6, RowVersion = RowVersions.Encode(t2.RowVersion) }))).IsSuccess.Should().BeTrue();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }))).IsSuccess.Should().BeTrue();
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0], GuestCount = guests, Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = guests } },
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return (v, order.Value);
    }

    private async Task<List<TableDto>> MapAsync() =>
        (await SendAsync(new GetTableMapQuery(IncludeInactive: false))).Value.Sections.SelectMany(s => s.Tables).ToList();

    [Fact]
    public async Task TableMap_JoinedTables_StayTwoTables_LinkedByAGroupWithTheSharedOrder()
    {
        var (_, order) = await JoinedPartyAsync();

        var map = await MapAsync();
        var t1 = map.Single(t => t.Code == "T01");
        var t2 = map.Single(t => t.Code == "T02");
        var t3 = map.Single(t => t.Code == "T03");

        t1.TableGroupId.Should().NotBeNull();
        t2.TableGroupId.Should().Be(t1.TableGroupId);
        (t1.IsGroupPrimary, t2.IsGroupPrimary).Should().Be((true, false));
        t1.GroupTableCodes.Should().Equal("T01", "T02");
        t2.GroupTableCodes.Should().Equal("T01", "T02");
        (t1.GroupOrderNumber, t2.GroupOrderNumber).Should().Be((order.OrderNumber, order.OrderNumber), "both tables name the shared order");
        (t1.Capacity, t1.OccupiedChairCount).Should().Be((4, 4));
        (t2.Capacity, t2.OccupiedChairCount).Should().Be((6, 6));
        (t1.GuestCount, t2.GuestCount).Should().Be((4, 6), "the map shows the guests sitting at each table; the whole party is on the primary details");
        t1.JoinBadgeText.Should().Be($"G{t1.TableGroupId} · #{order.OrderNumber} · with T02");
        t2.JoinBadgeText.Should().Be($"G{t1.TableGroupId} · #{order.OrderNumber} · with T01");
        t2.RunningBillTotal.Should().BeNull("only the primary carries the amount");
        t3.TableGroupId.Should().BeNull();
        t3.JoinBadgeText.Should().BeEmpty();
    }

    [Fact]
    public async Task TableDetail_OfAJoinedTable_ShowsTheSameLink_AndTheOrderOnlyToWhoMaySeeIt()
    {
        var (v, order) = await JoinedPartyAsync();
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;

        var own = await SendAsync(new GetTableQuery(v.Tables[1]));
        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);
        var stranger = await SendAsync(new GetTableQuery(v.Tables[1]));

        own.Value.Table.TableGroupId.Should().NotBeNull();
        own.Value.Table.GroupOrderNumber.Should().Be(order.OrderNumber);
        own.Value.Table.GuestCount.Should().Be(6, "a joined table counts the guests at its own chairs");
        (await SendAsync(new GetTableQuery(v.Tables[0]))).Value.Table.GuestCount.Should().Be(10, "the primary details carry the whole party");
        stranger.Value.Table.TableGroupId.Should().Be(own.Value.Table.TableGroupId, "that two tables are joined is not secret");
        stranger.Value.Table.GroupTableCodes.Should().Equal("T01", "T02");
        stranger.Value.Table.GroupOrderNumber.Should().BeNull("another waiter's order number stays hidden");
        stranger.Value.Table.JoinBadgeText.Should().Be($"G{own.Value.Table.TableGroupId} · with T01");
    }

    [Fact]
    public async Task FloorSummary_JoinedTables_CountOrderOnce()
    {
        var (v, order) = await JoinedPartyAsync(guests: 10);
        AsManager(v);

        var overview = await SendAsync(new GetTableOrderOverviewQuery(new[] { v.Tables[0], v.Tables[1] }));

        overview.IsSuccess.Should().BeTrue(overview.Error?.Message);
        var summary = overview.Value.Summary;
        summary.SelectedTableCount.Should().Be(2);
        summary.ActiveTableCount.Should().Be(1, "one party, one active table");
        summary.ActiveOrderCount.Should().Be(1);
        summary.GuestCount.Should().Be(10, "ten guests, not ten on each table");
        var primary = overview.Value.Tables.Single(r => r.TableCode == "T01");
        var companion = overview.Value.Tables.Single(r => r.TableCode == "T02");
        companion.TotalOrderValue.Should().Be(0m);
        summary.TotalOrderValue.Should().Be(primary.TotalOrderValue).And.BeGreaterThan(0m, "the amount of order #" + order.OrderNumber + " is shown once");
    }

    [Fact]
    public async Task Unmerge_WithSeatedGuests_IsRefused_ByBothRoutes_UntilTheyAreReleased()
    {
        var (v, order) = await JoinedPartyAsync(guests: 6);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await QueryAsync(db => db.OrderChairs.CountAsync(oc => oc.OrderId == order.Id && oc.Chair!.TableId == v.Tables[1] && oc.IsActive))).Should().Be(2, "six guests: four on T01, two on T02");

        var removed = await SendAsync(new RemoveTableFromGroupCommand(v.Tables[1]));
        var unmerged = await SendAsync(new UnmergeTableCommand(v.Tables[1]));

        removed.IsFailure.Should().BeTrue();
        removed.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        unmerged.IsFailure.Should().BeTrue();
        (await QueryAsync(db => db.TableGroups.AsNoTracking().SingleAsync())).Status.Should().Be(TableGroupStatus.Active);
        (await TableAsync(v.Tables[1])).MergedIntoTableId.Should().Be(v.Tables[0]);

        var companionChairs = (await TableAsync(v.Tables[1])).Chairs.Where(c => c.Status == ChairStatus.Occupied).Select(c => c.Id).ToList();
        var current = await SendAsync(new HotelPOS.Application.Features.Orders.Queries.GetOrderQuery(order.Id));
        (await SendAsync(new ChangeOrderChairsCommand(order.Id, Array.Empty<int>(), companionChairs, ChairReleaseReason.Left, current.Value.RowVersion))).IsSuccess.Should().BeTrue();

        (await SendAsync(new RemoveTableFromGroupCommand(v.Tables[1]))).IsSuccess.Should().BeTrue();
        (await TableAsync(v.Tables[1])).Status.Should().Be(TableStatus.Available);
    }
}

