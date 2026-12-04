using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Reservations.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 5 Task 2 (FLR-015, FLR-021, MT6, MT9): one command set joins and removes tables; the old merge/join routes are thin
// adapters over it; every case of the MT6 list gets the same answer from whichever way it is asked.
public class TableGroupCommandTests : FloorGroupTestBase
{
    public TableGroupCommandTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private void AsWaiter(Venue v) => CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

    private Task<HotelPOS.Application.Common.Results.Result<TableGroupDto>> JoinAsync(int primary, bool overrideReservation = false, params int[] tables) =>
        SendAsync(new JoinTablesToGroupCommand(primary, tables, overrideReservation));

    private Task<List<TableGroupMemberRow>> OpenMembersAsync(int tableId) =>
        QueryAsync(async db => await db.TableGroupMembers.AsNoTracking()
            .Where(m => m.LeftAtUtc == null && m.TableGroupId == db.TableGroupMembers.Where(x => x.TableId == tableId && x.LeftAtUtc == null).Select(x => x.TableGroupId).FirstOrDefault())
            .Select(m => new TableGroupMemberRow(m.TableId, m.IsPrimary))
            .ToListAsync());

    private sealed record TableGroupMemberRow(int TableId, bool IsPrimary);

    // Every row of the MT6 list. allowed + errorCode: the same answer whether the tables are merged or joined.
    [Theory]
    [InlineData("two-empty-tables", true, null)]
    [InlineData("three-empty-tables", true, null)]
    [InlineData("empty-table-into-an-occupied-group", true, null)]
    [InlineData("duplicate-join-is-a-quiet-repeat", true, null)]
    [InlineData("reserved-companion-within-the-window", false, ErrorCodes.TableReservedSoon)]
    [InlineData("reserved-companion-manager-override", true, null)]
    [InlineData("reserved-companion-waiter-override", false, ErrorCodes.Forbidden)]
    [InlineData("out-of-service-companion", false, ErrorCodes.TableNotAvailable)]
    [InlineData("after-the-bill-was-requested", false, ErrorCodes.InvalidStateTransition)]
    [InlineData("after-a-partial-payment", false, ErrorCodes.InvalidStateTransition)]
    [InlineData("after-full-settlement", false, ErrorCodes.InvalidStateTransition)]
    [InlineData("cyclic-the-group-primary-as-companion", false, ErrorCodes.TableHasOtherGuests)]
    // The keypad Occupy now seats the guests as an order of their own (FLR-002), so the table is refused as "has an order of its own".
    [InlineData("unrelated-occupied-table", false, ErrorCodes.TableGroupHasSeparateOrder)]
    [InlineData("companion-with-an-order-of-its-own", false, ErrorCodes.TableGroupHasSeparateOrder)]
    [InlineData("primary-with-two-separate-bills", false, ErrorCodes.TableGroupHasSeparateOrder)]
    public async Task JoinScenarios(string scenario, bool allowed, string? errorCode)
    {
        var v = await VenueAsync(3);
        var (t1, t2, t3) = (v.Tables[0], v.Tables[1], v.Tables[2]);
        var overrideReservation = false;
        var asManager = false;
        var companions = new[] { t2 };

        switch (scenario)
        {
            case "three-empty-tables":
                companions = new[] { t2, t3 };
                break;
            case "empty-table-into-an-occupied-group":
                await GroupAsync(v, t1, new[] { 1 }, guests: 1, submit: true);
                (await JoinAsync(t1, false, t3)).IsSuccess.Should().BeTrue();
                break;
            case "duplicate-join-is-a-quiet-repeat":
                (await JoinAsync(t1, false, t2)).IsSuccess.Should().BeTrue();
                break;
            case "reserved-companion-within-the-window":
            case "reserved-companion-manager-override":
            case "reserved-companion-waiter-override":
                await BookAsync(v, t2, minutesFromNow: 30);
                overrideReservation = scenario != "reserved-companion-within-the-window";
                asManager = scenario == "reserved-companion-manager-override";
                break;
            case "out-of-service-companion":
                CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
                (await SendAsync(new SetTableServiceStateCommand(t2, true))).IsSuccess.Should().BeTrue();
                break;
            case "after-the-bill-was-requested":
            case "after-a-partial-payment":
            case "after-full-settlement":
                var order = await GroupAsync(v, t1, new[] { 1 }, guests: 1, submit: true);
                if (scenario == "after-full-settlement")
                {
                    await PayAsync(v, order.Id);
                }
                else
                {
                    await CookAsync(v, order.Id);
                    await ServeAsync(v, order.Id);
                    AsWaiter(v);
                    var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
                    if (scenario == "after-a-partial-payment")
                    {
                        AsCashierA(v);
                        (await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, 100m), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
                    }
                }

                break;
            case "cyclic-the-group-primary-as-companion":
                (await JoinAsync(t1, false, t2)).IsSuccess.Should().BeTrue();
                (t1, t2) = (t2, t1);
                companions = new[] { t2 };
                break;
            case "unrelated-occupied-table":
                AsWaiter(v);
                (await SendAsync(new OccupyTableCommand(t2, new OccupyTableRequest { GuestCount = 2, RowVersion = await RowVersionOfAsync(t2) }))).IsSuccess.Should().BeTrue();
                break;
            case "companion-with-an-order-of-its-own":
                await GroupAsync(v, t2, new[] { 1 }, guests: 1, submit: false);
                break;
            case "primary-with-two-separate-bills":
                await GroupAsync(v, t1, new[] { 1 }, guests: 1, submit: false);
                await GroupAsync(v, t1, new[] { 2 }, guests: 1, submit: false);
                break;
        }

        if (asManager)
        {
            AsManager(v);
        }
        else
        {
            AsWaiter(v);
        }

        var joined = await SendAsync(new JoinTablesToGroupCommand(t1, companions, overrideReservation));

        if (allowed)
        {
            joined.IsSuccess.Should().BeTrue(joined.Error?.Message);
            joined.Value.TableIds.Should().Contain(new[] { t1 }.Concat(companions));
            var members = await OpenMembersAsync(t1);
            members.Select(m => m.TableId).Should().OnlyHaveUniqueItems().And.Contain(new[] { t1 }.Concat(companions));
            members.Single(m => m.IsPrimary).TableId.Should().Be(t1);
        }
        else
        {
            joined.IsFailure.Should().BeTrue("the join should have been refused");
            joined.Error!.Code.Should().Be(errorCode);
        }
    }

    private async Task<string> RowVersionOfAsync(int tableId) =>
        RowVersions.Encode((await TableAsync(tableId)).RowVersion);

    private async Task BookAsync(Venue v, int tableId, int minutesFromNow)
    {
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var booked = await SendAsync(new CreateReservationCommand(new CreateReservationRequest
        {
            TableId = tableId,
            CustomerName = "Rao",
            CustomerPhone = "9876543210",
            PartySize = 2,
            StartTimeUtc = Clock.UtcNow.AddMinutes(minutesFromNow),
            EndTimeUtc = Clock.UtcNow.AddMinutes(minutesFromNow + 90),
        }));
        booked.IsSuccess.Should().BeTrue(booked.Error?.Message);
    }

    [Fact]
    public async Task MergeAndJoinRoutes_ProduceTheSameGroupState_AndOneActiveJoinRow()
    {
        var v = await VenueAsync(6);
        AsWaiter(v);
        (await SendAsync(new OccupyTableCommand(v.Tables[0], new OccupyTableRequest { GuestCount = 2, RowVersion = await RowVersionOfAsync(v.Tables[0]) }))).IsSuccess.Should().BeTrue();
        var merged = await SendAsync(new MergeTablesCommand(v.Tables[0], new MergeTablesRequest { CompanionTableId = v.Tables[1] }));
        var joined = await SendAsync(new JoinTablesCommand(new JoinTablesRequest { PrimaryTableId = v.Tables[2], TableIds = new[] { v.Tables[3] } }));
        merged.IsSuccess.Should().BeTrue(merged.Error?.Message);
        joined.IsSuccess.Should().BeTrue(joined.Error?.Message);

        async Task<(int[] Members, bool CompanionLocked, int Joins)> StateAsync(int primary, int companion) =>
            (
                (await OpenMembersAsync(primary)).Select(m => m.TableId).OrderBy(i => i).ToArray(),
                (await TableAsync(companion)) is { MergedIntoTableId: { } p, Status: TableStatus.Occupied } && p == primary,
                await QueryAsync(db => db.TableJoins.CountAsync(j => j.IsActive && j.PrimaryTableId == primary)));

        var viaMerge = await StateAsync(v.Tables[0], v.Tables[1]);
        var viaJoin = await StateAsync(v.Tables[2], v.Tables[3]);
        viaMerge.Members.Should().Equal(v.Tables[0], v.Tables[1]);
        viaJoin.Members.Should().Equal(v.Tables[2], v.Tables[3]);
        (viaMerge.CompanionLocked, viaMerge.Joins).Should().Be((true, 1));
        (viaJoin.CompanionLocked, viaJoin.Joins).Should().Be((true, 1));
    }

    [Fact]
    public async Task ConcurrentJoinOfTheSameTable_TwoCommands_OneWins_AndTheLoserIsToldTheTableHasOtherGuests()
    {
        var v = await VenueAsync(3);
        AsWaiter(v);
        var gate = new TaskCompletionSource();
        var a = Task.Run(async () =>
        {
            await gate.Task;
            return await JoinAsync(v.Tables[0], false, v.Tables[2]);
        });
        var b = Task.Run(async () =>
        {
            await gate.Task;
            return await JoinAsync(v.Tables[1], false, v.Tables[2]);
        });
        gate.SetResult();

        var results = await Task.WhenAll(a, b);

        results.Count(r => r.IsSuccess).Should().Be(1, "exactly one group gets table 3");
        results.Single(r => r.IsFailure).Error!.Code.Should().Be(ErrorCodes.TableHasOtherGuests);
        (await QueryAsync(db => db.TableGroupMembers.CountAsync(m => m.TableId == v.Tables[2] && m.LeftAtUtc == null))).Should().Be(1);
    }

    [Fact]
    public async Task RemoveTableFromGroup_FreesTheCompanion_AndTheLastCompanionEndsTheGroup()
    {
        var v = await VenueAsync(3);
        AsWaiter(v);
        (await JoinAsync(v.Tables[0], false, v.Tables[1], v.Tables[2])).IsSuccess.Should().BeTrue();

        var first = await SendAsync(new RemoveTableFromGroupCommand(v.Tables[1]));
        first.IsSuccess.Should().BeTrue(first.Error?.Message);
        (await TableAsync(v.Tables[1])).Should().Match<HotelPOS.Domain.Floor.Table>(t => t.Status == TableStatus.Available && t.MergedIntoTableId == null);
        (await OpenMembersAsync(v.Tables[0])).Select(m => m.TableId).Should().BeEquivalentTo(new[] { v.Tables[0], v.Tables[2] });

        (await SendAsync(new RemoveTableFromGroupCommand(v.Tables[2]))).IsSuccess.Should().BeTrue();

        (await QueryAsync(db => db.TableGroups.AsNoTracking().SingleAsync())).Status.Should().Be(TableGroupStatus.Closed);
        (await QueryAsync(db => db.TableJoins.CountAsync(j => j.IsActive))).Should().Be(0);
    }

    [Fact]
    public async Task RemoveTableFromGroup_OfThePrimaryOrAFreeTable_IsRefused()
    {
        var v = await VenueAsync(3);
        AsWaiter(v);
        (await JoinAsync(v.Tables[0], false, v.Tables[1])).IsSuccess.Should().BeTrue();

        var primary = await SendAsync(new RemoveTableFromGroupCommand(v.Tables[0]));
        var stranger = await SendAsync(new RemoveTableFromGroupCommand(v.Tables[2]));

        primary.IsFailure.Should().BeTrue();
        primary.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        stranger.IsFailure.Should().BeTrue();
        (await OpenMembersAsync(v.Tables[0])).Should().HaveCount(2);
    }

    [Fact]
    public async Task JoinAndRemove_PublishTableGroupChanged_AndStillTheOldTableJoined()
    {
        var v = await VenueAsync(2);
        AsWaiter(v);
        (await JoinAsync(v.Tables[0], false, v.Tables[1])).IsSuccess.Should().BeTrue();

        var changed = Realtime.Events.Where(e => e.EventName == HubEvents.TableGroupChanged).Select(e => (TableGroupChangedEvent)e.Payload).ToList();
        changed.Should().ContainSingle();
        changed[0].Active.Should().BeTrue();
        changed[0].PrimaryTableId.Should().Be(v.Tables[0]);
        changed[0].TableIds.Should().BeEquivalentTo(v.Tables);
        changed[0].TableCodes.Should().Equal("T01", "T02");
        changed[0].PrimaryOrderId.Should().BeNull("the public event names no order (FLR-025)");
        Realtime.Events.Should().Contain(e => e.EventName == HubEvents.TableJoined, "older clients still listen to it for one release");

        (await SendAsync(new RemoveTableFromGroupCommand(v.Tables[1]))).IsSuccess.Should().BeTrue();

        Realtime.Events.Where(e => e.EventName == HubEvents.TableGroupChanged).Select(e => (TableGroupChangedEvent)e.Payload)
            .Should().HaveCount(2).And.Contain(e => !e.Active && e.PrimaryTableId == v.Tables[0]);
    }

    [Fact]
    public async Task TheGroupEnds_WhenItsPartyIsCancelled_AndTheEventSaysSo()
    {
        var v = await VenueAsync(2);
        AsWaiter(v);
        var order = await GroupAsync(v, v.Tables[0], new[] { 1 }, guests: 1, submit: false);
        (await JoinAsync(v.Tables[0], false, v.Tables[1])).IsSuccess.Should().BeTrue();
        Realtime.Reset();

        (await SendAsync(new CancelOrderCommand(order.Id, new HotelPOS.Contracts.Orders.CancelOrderRequest { Reason = "left" }))).IsSuccess.Should().BeTrue();

        (await QueryAsync(db => db.TableGroups.AsNoTracking().SingleAsync())).Status.Should().Be(TableGroupStatus.Closed);
        (await TableAsync(v.Tables[1])).Status.Should().Be(TableStatus.Available);
        Realtime.Events.Where(e => e.EventName == HubEvents.TableGroupChanged).Select(e => (TableGroupChangedEvent)e.Payload)
            .Should().ContainSingle(e => !e.Active);
    }
}
