using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 4 Task 8 (FLR-024, FLR-025): taking seats away from a table keeps what happened on them, and the public table event
// says nothing about who sits there.
public class ChairHistoryTests : FloorGroupTestBase
{
    public ChairHistoryTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<HotelPOS.Application.Common.Results.Result<TableDto>> SetCapacityAsync(int tableId, int capacity)
    {
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
        var table = await TableAsync(tableId);
        var section = table.SectionId;
        return await SendAsync(new UpdateTableCommand(tableId, new UpdateTableRequest
        {
            Code = table.Code,
            SectionId = section,
            Capacity = capacity,
            RowVersion = RowVersions.Encode(table.RowVersion),
        }));
    }

    [Fact]
    public async Task ReducingCapacity_KeepsAllocationHistory()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var group = await GroupAsync(v, tableId, new[] { 3, 4 }, guests: 2, submit: true);
        await PayAsync(v, group.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new HotelPOS.Application.Features.Orders.Commands.MarkGroupDepartedCommand(group.Id))).IsSuccess.Should().BeTrue();

        var reduced = await SetCapacityAsync(tableId, 2);

        reduced.IsSuccess.Should().BeTrue(reduced.Error?.Message);
        reduced.Value.Capacity.Should().Be(2);
        reduced.Value.Chairs.Select(c => c.Number).Should().Equal(1, 2);
        var chairs = await QueryAsync(db => db.Chairs.AsNoTracking().Where(c => c.TableId == tableId).OrderBy(c => c.Number).ToListAsync());
        chairs.Select(c => (c.Number, c.IsActive)).Should().Equal((1, true), (2, true), (3, false), (4, false));
        var history = await LinksAsync(group.Id);
        history.Should().HaveCount(2, "the group's chairs and what happened to them are still on record");
        history.Should().OnlyContain(l => !l.IsActive && l.ReleaseReason == ChairReleaseReason.Departed && l.Chair != null);

        // The seats come back when the table grows again: the same chairs, not new ones.
        var grown = await SetCapacityAsync(tableId, 4);
        grown.IsSuccess.Should().BeTrue(grown.Error?.Message);
        (await QueryAsync(db => db.Chairs.AsNoTracking().Where(c => c.TableId == tableId).CountAsync())).Should().Be(4);
        grown.Value.Chairs.Select(c => c.Number).Should().Equal(1, 2, 3, 4);
        (await LinksAsync(group.Id)).Should().HaveCount(2);
    }

    [Fact]
    public async Task ReducingCapacity_IsRefusedWhileAChairIsAllocated()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 1, 4 }, guests: 2, submit: false);

        var reduced = await SetCapacityAsync(tableId, 2);

        reduced.IsFailure.Should().BeTrue();
        reduced.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free, ChairStatus.Occupied);
    }

    [Fact]
    public async Task ASeatTheTableLost_CannotBeGivenOut()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        (await SetCapacityAsync(tableId, 2)).IsSuccess.Should().BeTrue();

        var seated = await TryGroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: false);

        seated.IsFailure.Should().BeTrue();
        seated.Error!.Message.Should().Contain("does not have chair 3");
        var detail = await SendAsync(new GetTableQuery(tableId));
        detail.Value.Table.Chairs.Select(c => c.Number).Should().Equal(1, 2);
    }

    [Fact]
    public async Task TableStatusEvent_HasNoOrderIdentity()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var group = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        Realtime.Events.Should().Contain(e => e.EventName == HubEvents.TableStatusChanged);

        var tableEvents = Realtime.Events.Where(e => e.EventName == HubEvents.TableStatusChanged).ToList();

        tableEvents.Should().OnlyContain(e => e.Audience.Everyone, "this is the public table event");
        tableEvents.Select(e => (TableStatusChangedEvent)e.Payload).Should().OnlyContain(p => p.OrderId == null && p.OrderNumber == null);
        (await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == group.Id))).OrderNumber.Should().BeGreaterThan(0);
    }
}
