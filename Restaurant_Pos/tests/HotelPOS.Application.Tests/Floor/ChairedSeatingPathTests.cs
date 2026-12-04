using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Reservations.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Final gap closure (FLR-002 remainder): every way of seating guests on a table that has chairs goes through the chair-based
// workflow. The desktop keypad "Occupy" (and the "seat reservation" step that follows it) used to flip the table to Occupied with
// no chairs, so a later chair pick on that table could double-seat. No seating path may do that any more.
public class ChairedSeatingPathTests : FloorGroupTestBase
{
    public ChairedSeatingPathTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<string> RowVersionAsync(int tableId) =>
        HotelPOS.Application.Common.RowVersions.Encode((await TableAsync(tableId)).RowVersion);

    private async Task<List<OrderChair>> ActiveLinksForTableAsync(int tableId) =>
        await QueryAsync(db => db.OrderChairs.AsNoTracking().Include(oc => oc.Chair)
            .Where(oc => oc.IsActive && oc.Chair!.TableId == tableId).OrderBy(oc => oc.Chair!.Number).ToListAsync());

    [Fact]
    public async Task Occupy_OnAChairedTable_AllocatesOneRealChairPerGuest()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var occupied = await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 3, RowVersion = await RowVersionAsync(tableId) }));

        occupied.IsSuccess.Should().BeTrue(occupied.Error?.Message);
        occupied.Value.Status.Should().Be(TableStatus.Ordering, "the seated party is an empty draft order");
        occupied.Value.GuestCount.Should().Be(3);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free);
        (await ActiveLinksForTableAsync(tableId)).Should().HaveCount(3, "the party holds its chairs through a seated order, not a bare flag on the table");
    }

    [Fact]
    public async Task Occupy_ThenALaterChairPickOnTheSameChairs_IsRefusedAsAChairConflict()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 2, RowVersion = await RowVersionAsync(tableId) }))).IsSuccess.Should().BeTrue();

        var clash = await TryGroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: false);

        clash.IsFailure.Should().BeTrue();
        clash.Error!.Code.Should().Be(ErrorCodes.ChairConflict);
        (await TryGroupAsync(v, tableId, new[] { 3, 4 }, guests: 2, submit: false)).IsSuccess.Should().BeTrue("the free chairs stay selectable");
    }

    [Fact]
    public async Task Occupy_WithMoreGuestsThanChairs_IsRefusedWithAClearMessage_AndSeatsNobody()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 5, RowVersion = await RowVersionAsync(tableId) }));

        result.IsFailure.Should().BeTrue();
        result.Error!.Message.Should().NotBeNullOrWhiteSpace();
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Available);
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public async Task Occupy_StillRefusesAStaleRowVersion_WithoutSeatingAnybody()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 2, RowVersion = HotelPOS.Application.Common.RowVersions.Encode(7) }));

        result.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public async Task SeatingAReservationWithNoChairsNamed_OnAChairedTable_TakesRealChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        AsManager(v);
        var booked = await SendAsync(new CreateReservationCommand(new CreateReservationRequest
        {
            TableId = tableId,
            CustomerName = "Rao",
            CustomerPhone = "9876543210",
            PartySize = 3,
            StartTimeUtc = Clock.UtcNow.AddMinutes(10),
            EndTimeUtc = Clock.UtcNow.AddHours(2),
        }));
        booked.IsSuccess.Should().BeTrue(booked.Error?.Message);
        // A booking that names no chairs holds the whole table; once it is seated the party takes its own chairs only.
        var seated = await SendAsync(new SeatReservationCommand(booked.Value.Id, new SeatReservationRequest { RowVersion = booked.Value.RowVersion }));

        seated.IsSuccess.Should().BeTrue(seated.Error?.Message);
        (await ActiveLinksForTableAsync(tableId)).Should().NotBeEmpty("a seated reservation holds chairs through its order");
        (await TableAsync(tableId)).Status.Should().NotBe(TableStatus.Available);
    }

    public enum SeatingPath
    {
        KeypadOccupy,
        SeatParty,
        SeatReservation,
        SeatWaitlist,
        CreateOrderWithoutChairs,
    }

    [Theory]
    [InlineData(SeatingPath.KeypadOccupy)]
    [InlineData(SeatingPath.SeatParty)]
    [InlineData(SeatingPath.SeatReservation)]
    [InlineData(SeatingPath.SeatWaitlist)]
    [InlineData(SeatingPath.CreateOrderWithoutChairs)]
    public async Task NoSeatingPath_CanSeatAChairedTableWithoutChairs(SeatingPath path)
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        const int guests = 2;

        switch (path)
        {
            case SeatingPath.KeypadOccupy:
                CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
                (await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = guests, RowVersion = await RowVersionAsync(tableId) }))).IsSuccess.Should().BeTrue();
                break;
            case SeatingPath.SeatParty:
                CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
                (await SendAsync(new SeatPartyCommand(tableId, new SeatPartyRequest { GuestCount = guests }))).IsSuccess.Should().BeTrue();
                break;
            case SeatingPath.SeatReservation:
                AsManager(v);
                var booked = await SendAsync(new CreateReservationCommand(new CreateReservationRequest
                {
                    TableId = tableId, CustomerName = "Nair", CustomerPhone = "9876543210", PartySize = guests,
                    StartTimeUtc = Clock.UtcNow.AddMinutes(5), EndTimeUtc = Clock.UtcNow.AddHours(2),
                }));
                (await SendAsync(new SeatReservationCommand(booked.Value.Id, new SeatReservationRequest { RowVersion = booked.Value.RowVersion }))).IsSuccess.Should().BeTrue();
                break;
            case SeatingPath.SeatWaitlist:
                AsManager(v);
                var entry = await SendAsync(new AddToWaitlistCommand(new CreateWaitlistRequest { CustomerName = "Iyer", CustomerPhone = "9876543210", GuestCount = guests }));
                (await SendAsync(new SeatWaitlistEntryCommand(entry.Value.Id, new SeatWaitlistRequest { TableId = tableId }))).IsSuccess.Should().BeTrue();
                break;
            case SeatingPath.CreateOrderWithoutChairs:
                CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
                (await SendAsync(new CreateOrderCommand(new CreateOrderRequest
                {
                    TableId = tableId, GuestCount = guests, Submit = false,
                    Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
                }))).IsSuccess.Should().BeTrue();
                break;
        }

        var table = await TableAsync(tableId);
        table.Status.Should().NotBe(TableStatus.Available);
        var held = await ActiveLinksForTableAsync(tableId);
        held.Count.Should().BeGreaterThanOrEqualTo(1, $"{path} must not seat a chaired table with no chairs");
        table.Chairs.Count(c => c.Status == ChairStatus.Occupied).Should().Be(held.Count);
        held.Count.Should().Be(guests, "one chair per guest");
    }

    // The old keypad flow: Occupy, then (optionally merge a companion and) order with a guest count. The order is the seated party's
    // order, not a second one, and the party never holds more chairs than it needs.
    [Fact]
    public async Task OccupyThenOrder_TheOrderTakesOverTheSeatedParty_NoSecondGroup_NoDoubleChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var occupied = (await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 2, RowVersion = await RowVersionAsync(tableId) }))).Value;

        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId, GuestCount = 2, Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 2 } },
        }));

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        order.Value.Id.Should().Be(occupied.CurrentOrderId, "the party's own order is filled in");
        order.Value.Status.Should().Be(OrderStatus.Submitted);
        (await QueryAsync(db => db.Orders.CountAsync(o => o.TableId == tableId))).Should().Be(1);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task OccupyThenOrderForMoreGuests_TopsUpTheChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 2, RowVersion = await RowVersionAsync(tableId) }));

        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId, GuestCount = 4, Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }));

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Occupied);
        (await LinksAsync(order.Value.Id)).Count(l => l.IsActive).Should().Be(4);
    }

    [Fact]
    public async Task OccupyThenAnotherWaitersOrder_IsRefused_TheSeatedPartyBelongsToTheFirst()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 2, RowVersion = await RowVersionAsync(tableId) }));
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;
        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);

        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId, GuestCount = 2, Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }));

        order.IsFailure.Should().BeTrue();
        order.Error!.Code.Should().Be(ErrorCodes.TableNotAvailable);
    }

    [Fact]
    public async Task ReleasingAKeypadSeatedTable_BeforeAnythingWasOrdered_FreesTheChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        await SendAsync(new OccupyTableCommand(tableId, new OccupyTableRequest { GuestCount = 3, RowVersion = await RowVersionAsync(tableId) }));

        var released = await SendAsync(new ReleaseTableCommand(tableId));

        released.IsSuccess.Should().BeTrue(released.Error?.Message);
        released.Value.Status.Should().Be(TableStatus.Available);
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
    }
}
