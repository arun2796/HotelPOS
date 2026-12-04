using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Print.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 5 Task 4 (MT1, MT5, FLR-006, FLR-016): a dish names the table it is served at, the one KOT shows both tables, and the
// party leaving (paying, cancelling, being moved) lets go of the chairs on every table and ends the group.
public class JoinedTableSettlementTests : FloorGroupTestBase
{
    public JoinedTableSettlementTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // T01 with 4 chairs and T02 with 6, joined (T01 leads); T03 alone.
    private async Task<Venue> JoinedVenueAsync()
    {
        var v = await VenueAsync(3);
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var t2 = await TableAsync(v.Tables[1]);
        (await SendAsync(new UpdateTableCommand(t2.Id, new UpdateTableRequest { Code = t2.Code, SectionId = t2.SectionId, Capacity = 6, RowVersion = RowVersions.Encode(t2.RowVersion) }))).IsSuccess.Should().BeTrue();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }))).IsSuccess.Should().BeTrue();
        return v;
    }

    private async Task<OrderDetailDto> PartyOfTenAsync(Venue v, bool submit = true)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0],
            GuestCount = 10,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            Submit = submit,
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value;
    }

    private async Task<TableGroupState> GroupAsync(Venue v)
    {
        var groups = await QueryAsync(db => db.TableGroups.AsNoTracking().ToListAsync());
        return new TableGroupState(
            groups.SingleOrDefault()?.Status,
            await ChairStatusesAsync(v.Tables[0]),
            await ChairStatusesAsync(v.Tables[1]),
            (await TableAsync(v.Tables[0])).Status,
            (await TableAsync(v.Tables[1])).Status,
            (await TableAsync(v.Tables[1])).MergedIntoTableId);
    }

    private sealed record TableGroupState(TableGroupStatus? Group, ChairStatus[] T1, ChairStatus[] T2, TableStatus Table1, TableStatus Table2, int? Table2MergedInto);

    [Fact]
    public async Task KotLinesCarryServingTable_OneTicketForBothTables()
    {
        var v = await JoinedVenueAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var created = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0],
            GuestCount = 10,
            Submit = true,
            Items = new[]
            {
                new OrderItemInput { MenuItemId = v.Biryani, Quantity = 4, ServingTableId = v.Tables[0] },
                new OrderItemInput { MenuItemId = v.Biryani, Quantity = 6, ServingTableId = v.Tables[1] },
            },
        }));

        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        created.Value.Items.Select(i => (i.Quantity, i.ServingTableCode)).Should().BeEquivalentTo(new[] { (4, "T01"), (6, "T02") });
        created.Value.Tickets.Should().ContainSingle("one KOT for the whole party, whichever table a dish is served at");
        var ticketId = created.Value.Tickets.Single().Id;
        var ticket = await SendAsync(new GetKitchenTicketQuery(ticketId));
        ticket.Value.Items.Select(i => (i.Quantity, i.ServingTableCode)).Should().BeEquivalentTo(new[] { (4, "T01"), (6, "T02") });
        var document = await SendAsync(new GetKitchenTicketDocumentQuery(ticketId));
        document.Value.Items.Select(i => (i.Quantity, i.ServingTableCode)).Should().BeEquivalentTo(new[] { (4, "T01"), (6, "T02") });
        document.Value.MergedWith.Should().Be("T02");
    }

    [Fact]
    public async Task AServingTableOutsideTheGroup_IsRefused_AndADishWithNoneKeepsNone()
    {
        var v = await JoinedVenueAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var foreign = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0],
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingTableId = v.Tables[2] } },
        }));
        var plain = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0],
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }));

        foreign.IsFailure.Should().BeTrue();
        foreign.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        foreign.Error.Message.Should().Contain("not part of this order");
        plain.IsSuccess.Should().BeTrue(plain.Error?.Message);
        plain.Value.Items.Should().OnlyContain(i => i.ServingTableId == null && i.ServingTableCode == null);
    }

    [Fact]
    public async Task SettlingSharedOrder_FreesChairsOnBothTables_AndClosesGroupAtDeparture()
    {
        var v = await JoinedVenueAsync();
        var order = await PartyOfTenAsync(v);

        await PayAsync(v, order.Id);

        var paid = await GroupAsync(v);
        paid.T1.Should().OnlyContain(s => s == ChairStatus.PaidSeated);
        paid.T2.Should().OnlyContain(s => s == ChairStatus.PaidSeated);
        paid.Group.Should().Be(TableGroupStatus.Active, "the party is still sitting (BD-01, BD-03)");

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(order.Id))).IsSuccess.Should().BeTrue();

        var left = await GroupAsync(v);
        left.T1.Should().OnlyContain(s => s == ChairStatus.Free);
        left.T2.Should().OnlyContain(s => s == ChairStatus.Free);
        left.Group.Should().Be(TableGroupStatus.Closed, "the group ends when the party leaves (BD-03)");
        (left.Table1, left.Table2, left.Table2MergedInto).Should().Be((TableStatus.Available, TableStatus.Available, (int?)null));
        (await LinksAsync(order.Id)).Should().OnlyContain(l => !l.IsActive && l.ReleaseReason == ChairReleaseReason.Departed);
    }

    [Fact]
    public async Task CancellingTheSharedOrder_FreesChairsOnBothTables_AndEndsTheGroup()
    {
        var v = await JoinedVenueAsync();
        var order = await PartyOfTenAsync(v, submit: false);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new CancelOrderCommand(order.Id, new CancelOrderRequest { Reason = "left" }))).IsSuccess.Should().BeTrue();

        var state = await GroupAsync(v);
        state.T1.Should().OnlyContain(s => s == ChairStatus.Free);
        state.T2.Should().OnlyContain(s => s == ChairStatus.Free);
        (state.Group, state.Table1, state.Table2, state.Table2MergedInto).Should().Be((TableGroupStatus.Closed, TableStatus.Available, TableStatus.Available, (int?)null));
    }

    [Fact]
    public async Task WithCleaningRequired_TheGroupEndsOnlyWhenTheChairsOfEveryTableAreClean()
    {
        var v = await JoinedVenueAsync();
        await SetSettingAsync(SettingKeys.FloorCleaningRequired, "true");
        var order = await PartyOfTenAsync(v);
        await PayAsync(v, order.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(order.Id))).IsSuccess.Should().BeTrue();

        var wiping = await GroupAsync(v);
        wiping.T1.Should().OnlyContain(s => s == ChairStatus.Cleaning);
        wiping.T2.Should().OnlyContain(s => s == ChairStatus.Cleaning);
        wiping.Group.Should().Be(TableGroupStatus.Active, "nothing is clean yet");

        var t1Ids = (await TableAsync(v.Tables[0])).Chairs.Select(c => c.Id).ToList();
        (await SendAsync(new MarkChairsCleanCommand(v.Tables[0], t1Ids))).IsSuccess.Should().BeTrue();
        (await GroupAsync(v)).Group.Should().Be(TableGroupStatus.Active, "the second table is still being wiped");

        var t2Ids = (await TableAsync(v.Tables[1])).Chairs.Select(c => c.Id).ToList();
        (await SendAsync(new MarkChairsCleanCommand(v.Tables[1], t2Ids))).IsSuccess.Should().BeTrue();

        var clean = await GroupAsync(v);
        (clean.Group, clean.Table1, clean.Table2, clean.Table2MergedInto).Should().Be((TableGroupStatus.Closed, TableStatus.Available, TableStatus.Available, (int?)null));
    }

    [Fact]
    public async Task MovingAGroupedOrder_MovesAllMembersOrIsRefused()
    {
        var v = await JoinedVenueAsync();
        var order = await PartyOfTenAsync(v, submit: false);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var refused = await SendAsync(new MoveOrderCommand(order.Id, new MoveOrderRequest { TargetTableId = v.Tables[2], RowVersion = order.RowVersion }));

        refused.IsFailure.Should().BeTrue("six of the guests sit on the joined table");
        refused.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        (await GroupAsync(v)).Group.Should().Be(TableGroupStatus.Active);
        (await ChairRowsOfOrderAsync(order.Id)).Should().Be(10, "nothing moved");

        // The guests of the joined table get up first; then the rest of the party can move and the group ends.
        var t2Chairs = (await TableAsync(v.Tables[1])).Chairs.Select(c => c.Id).ToList();
        var current = await SendAsync(new GetOrderQuery(order.Id));
        (await SendAsync(new ChangeOrderChairsCommand(order.Id, Array.Empty<int>(), t2Chairs, ChairReleaseReason.Left, current.Value.RowVersion))).IsSuccess.Should().BeTrue();
        var again = await SendAsync(new GetOrderQuery(order.Id));
        var moved = await SendAsync(new MoveOrderCommand(order.Id, new MoveOrderRequest { TargetTableId = v.Tables[2], RowVersion = again.Value.RowVersion }));

        moved.IsSuccess.Should().BeTrue(moved.Error?.Message);
        var state = await GroupAsync(v);
        (state.Group, state.Table1, state.Table2, state.Table2MergedInto).Should().Be((TableGroupStatus.Closed, TableStatus.Available, TableStatus.Available, (int?)null));
        (await TableAsync(v.Tables[2])).Status.Should().NotBe(TableStatus.Available);
    }

    private Task<int> ChairRowsOfOrderAsync(int orderId) =>
        QueryAsync(db => db.OrderChairs.CountAsync(oc => oc.OrderId == orderId && oc.IsActive));
}
