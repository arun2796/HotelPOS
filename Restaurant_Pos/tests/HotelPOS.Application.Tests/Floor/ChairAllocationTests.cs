using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Reservations.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 4 Task 4 (FLR-002, FLR-017, FLR-019, FLR-020): every dine-in group holds real chairs, chosen or allocated, and one
// seating path (SeatParty) serves walk-ins, bookings and the waitlist.
public class ChairAllocationTests : FloorGroupTestBase
{
    public ChairAllocationTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<HotelPOS.Application.Common.Results.Result<OrderDetailDto>> ChairlessAsync(Venue v, int tableId, int guests, bool submit = false)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        return await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = guests,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            Submit = submit,
        }));
    }

    [Fact]
    public async Task DineInWithoutChairs_AllocatesGuestCountFreeChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];

        var order = await ChairlessAsync(v, tableId, guests: 3, submit: true);

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        order.Value.ChairNumbers.Should().Equal(1, 2, 3);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free);
        (await LinksAsync(order.Value.Id)).Should().HaveCount(3).And.OnlyContain(l => l.IsActive);
        (await TableAsync(tableId)).GuestCount.Should().Be(3);
    }

    [Fact]
    public async Task DineInWithoutChairs_SkipsChairsThatAreStillTaken()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);

        var order = await ChairlessAsync(v, tableId, guests: 2);

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        order.Value.ChairNumbers.Should().Equal(3, 4);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Occupied, ChairStatus.Occupied);
    }

    [Fact]
    public async Task DineInNeedingMoreChairsThanFree_IsRefused()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);

        var order = await ChairlessAsync(v, tableId, guests: 3);

        order.IsFailure.Should().BeTrue();
        order.Error!.Code.Should().Be(ErrorCodes.NotEnoughChairs);
        order.Error.Message.Should().Contain("2 free chairs").And.Contain("3 guests");
        (await QueryAsync(db => db.Orders.CountAsync(o => o.TableId == tableId))).Should().Be(1, "only the paid group exists");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task ReservedChair_OnlyTheReservationCanTakeIt()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        AsManager(v);
        var res = (await SendAsync(new CreateReservationCommand(new CreateReservationRequest
        {
            TableId = tableId,
            CustomerName = "Kumar",
            CustomerPhone = "9998887776",
            PartySize = 2,
            StartTimeUtc = Clock.UtcNow.AddMinutes(10),
            EndTimeUtc = Clock.UtcNow.AddMinutes(70),
            ChairNumbers = new[] { 2, 3 },
        }))).Value;
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Reserved, ChairStatus.Reserved, ChairStatus.Free);

        var walkIn = await TryGroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: false);

        walkIn.IsFailure.Should().BeTrue();
        walkIn.Error!.Message.Should().Contain("T01-C2").And.Contain("reserved").And.Contain("Kumar");

        AsManager(v);
        var seated = await SendAsync(new SeatReservationCommand(res.Id, new SeatReservationRequest { RowVersion = res.RowVersion }));
        seated.IsSuccess.Should().BeTrue(seated.Error?.Message);
        seated.Value.Status.Should().Be(ReservationStatus.Seated);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free);
        var group = await QueryAsync(db => db.Orders.SingleAsync(o => o.TableId == tableId));
        (await LinksAsync(group.Id)).Select(l => l.Chair!.Number).Should().Equal(2, 3);
    }

    [Fact]
    public async Task AChairBeingCleaned_IsNeverGivenToANewGroup()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await SetSettingAsync(SettingKeys.FloorCleaningRequired, "true");
        var a = await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        await PayAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        var result = await TryGroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false);

        result.IsFailure.Should().BeTrue();
        result.Error!.Message.Should().Contain("T01-C1").And.Contain("cleaned");
    }

    [Fact]
    public async Task WaitlistSeat_AllocatesChairs()
    {
        var v = await VenueAsync(2);
        AsManager(v);
        var entry = (await SendAsync(new AddToWaitlistCommand(new CreateWaitlistRequest { CustomerName = "Arjun", CustomerPhone = "9998887776", GuestCount = 3 }))).Value;

        var seated = await SendAsync(new SeatWaitlistEntryCommand(entry.Id, new SeatWaitlistRequest { TableId = v.Tables[0] }));

        seated.IsSuccess.Should().BeTrue(seated.Error?.Message);
        (await ChairStatusesAsync(v.Tables[0])).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free);
        var group = await QueryAsync(db => db.Orders.SingleAsync(o => o.TableId == v.Tables[0]));
        group.GuestCount.Should().Be(3);
        group.Status.Should().Be(HotelPOS.Contracts.Enums.OrderStatus.Draft);
        (await QueryAsync(db => db.WaitlistEntries.SingleAsync())).IsWaiting.Should().BeFalse();
    }

    [Fact]
    public async Task WaitlistSeat_OnATableWithTooFewFreeChairs_IsRefused_AndTheEntryKeepsWaiting()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);
        AsManager(v);
        var entry = (await SendAsync(new AddToWaitlistCommand(new CreateWaitlistRequest { CustomerName = "Arjun", CustomerPhone = "9998887776", GuestCount = 3 }))).Value;

        var seated = await SendAsync(new SeatWaitlistEntryCommand(entry.Id, new SeatWaitlistRequest { TableId = tableId }));

        seated.IsFailure.Should().BeTrue();
        seated.Error!.Code.Should().Be(ErrorCodes.NotEnoughChairs);
        (await QueryAsync(db => db.WaitlistEntries.SingleAsync())).IsWaiting.Should().BeTrue();
    }

    [Fact]
    public async Task SeatParty_WalkIn_HoldsTheChosenChairs_AsADraftGroupOfItsOwn()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var seated = await SendAsync(new SeatPartyCommand(tableId, new SeatPartyRequest { GuestCount = 2, ChairNumbers = new[] { 3, 4 } }));

        seated.IsSuccess.Should().BeTrue(seated.Error?.Message);
        seated.Value.ChairNumbers.Should().Equal(3, 4);
        seated.Value.Status.Should().Be(HotelPOS.Contracts.Enums.OrderStatus.Draft);
        seated.Value.BillLetter.Should().Be("B");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Occupied);
    }

    [Fact]
    public async Task SeatParty_WithoutChairs_TakesTheLowestFreeOnes_OrIsRefused()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: false);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var seated = await SendAsync(new SeatPartyCommand(tableId, new SeatPartyRequest { GuestCount = 2 }));
        seated.IsSuccess.Should().BeTrue(seated.Error?.Message);
        seated.Value.ChairNumbers.Should().Equal(1, 3);

        var tooMany = await SendAsync(new SeatPartyCommand(tableId, new SeatPartyRequest { GuestCount = 2 }));
        tooMany.IsFailure.Should().BeTrue();
        tooMany.Error!.Code.Should().Be(ErrorCodes.NotEnoughChairs);
    }

    [Fact]
    public async Task ItemChairMustBelongToTheOrder()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var chair1 = await ChairIdAsync(tableId, 1);
        var chair3 = await ChairIdAsync(tableId, 3);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var foreign = await SendAsync(new AppendOrderItemsCommand(a.Id, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ChairId = chair3 } },
        }));
        var own = await SendAsync(new AppendOrderItemsCommand(a.Id, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ChairId = chair1 } },
        }));

        foreign.IsFailure.Should().BeTrue();
        foreign.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        own.IsSuccess.Should().BeTrue(own.Error?.Message);
    }

    [Fact]
    public async Task ItemChairOnANewOrder_MustBeOneOfItsChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var chair4 = await ChairIdAsync(tableId, 4);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = 2,
            ChairNumbers = new[] { 1, 2 },
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ChairId = chair4 } },
        }));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free, "nothing was created");
    }
}
