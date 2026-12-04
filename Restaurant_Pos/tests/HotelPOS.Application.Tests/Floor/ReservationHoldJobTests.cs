using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Reservations;
using HotelPOS.Application.Features.Reservations.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Reservations;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Floor;

// Final gap closure (FLR-018 remainder, FLR-019 follow-up): the hold job marks a booking's chairs Reserved when its window opens and
// the chairs are freed again on cancel, no-show and overdue; the waiting list promotes the longest-waiting party that fits free chairs.
public class ReservationHoldJobTests : FloorGroupTestBase
{
    public ReservationHoldJobTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<ReservationDto> BookAsync(Venue v, int tableId, int hoursAhead, params int[] chairs)
    {
        AsManager(v);
        var booked = await SendAsync(new CreateReservationCommand(new CreateReservationRequest
        {
            TableId = tableId,
            CustomerName = "Pillai",
            CustomerPhone = "9876501234",
            PartySize = Math.Max(1, chairs.Length),
            StartTimeUtc = Clock.UtcNow.AddHours(hoursAhead),
            EndTimeUtc = Clock.UtcNow.AddHours(hoursAhead + 2),
            ChairNumbers = chairs,
        }));
        booked.IsSuccess.Should().BeTrue(booked.Error?.Message);
        return booked.Value;
    }

    private async Task<int> RunHoldJobAsync()
    {
        await using var scope = Fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChairReservationSync>().ReserveOpeningReservationsAsync(CancellationToken.None, immediatePublish: true);
    }

    private async Task<int> RunOverdueJobAsync()
    {
        await using var scope = Fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ChairReservationSync>().ProcessOverdueReservationsAsync(CancellationToken.None, immediatePublish: true);
    }

    [Fact]
    public async Task AFarAwayBooking_HoldsNothingYet_ThenItsChairsBecomeReservedWhenTheWindowOpens()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await BookAsync(v, tableId, hoursAhead: 5, 2, 3);
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await RunHoldJobAsync()).Should().Be(0, "the window is still hours away");

        Clock.Advance(TimeSpan.FromHours(4).Add(TimeSpan.FromMinutes(10)));
        (await RunHoldJobAsync()).Should().Be(2);

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Reserved, ChairStatus.Reserved, ChairStatus.Free);
        var walkIn = await TryGroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: false);
        walkIn.IsFailure.Should().BeTrue("a walk-in cannot take a chair held for a booking");
        walkIn.Error!.Message.Should().Contain("T01-C2");
        (await RunHoldJobAsync()).Should().Be(0, "running the job again changes nothing");
    }

    [Fact]
    public async Task TheHoldJob_NeverTouchesAChairSomeoneIsSittingOn()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await BookAsync(v, tableId, hoursAhead: 2, 1, 2);
        await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        Clock.Advance(TimeSpan.FromHours(1).Add(TimeSpan.FromMinutes(5)));

        (await RunHoldJobAsync()).Should().Be(1);

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Reserved, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task CancellingOrNoShow_FreesTheHeldChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var cancelled = await BookAsync(v, tableId, hoursAhead: 1, 1, 2);
        var missed = await BookAsync(v, tableId, hoursAhead: 1, 3, 4);
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Reserved, "a booking inside the window holds its chairs at once");

        AsManager(v);
        (await SendAsync(new CancelReservationCommand(cancelled.Id, new CancelReservationRequest { RowVersion = cancelled.RowVersion }))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Free, ChairStatus.Reserved, ChairStatus.Reserved);

        Clock.Advance(TimeSpan.FromHours(1));
        (await SendAsync(new MarkNoShowReservationCommand(missed.Id, new MarkNoShowRequest { RowVersion = missed.RowVersion }))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public async Task AnOverdueBooking_IsReleasedByTheSweep_AndNotReservedAgainByTheHoldJob()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await BookAsync(v, tableId, hoursAhead: 1, 1);
        (await ChairStatusesAsync(tableId)).Should().Contain(ChairStatus.Reserved);

        Clock.Advance(TimeSpan.FromHours(1).Add(TimeSpan.FromMinutes(30)));
        (await RunHoldJobAsync()).Should().Be(0, "past its grace time the booking no longer holds chairs");
        (await RunOverdueJobAsync()).Should().Be(1);

        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await RunHoldJobAsync()).Should().Be(0);
    }

    [Fact]
    public async Task WaitingListPromotion_SeatsTheLongestWaitingPartyThatFitsTheFreeChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true); // two chairs left
        AsManager(v);
        var tooBig = (await SendAsync(new AddToWaitlistCommand(new CreateWaitlistRequest { CustomerName = "Big", CustomerPhone = "9876501234", GuestCount = 3 }))).Value;
        Clock.Advance(TimeSpan.FromMinutes(1));
        var fits = (await SendAsync(new AddToWaitlistCommand(new CreateWaitlistRequest { CustomerName = "Fits", CustomerPhone = "9876501235", GuestCount = 2 }))).Value;
        Clock.Advance(TimeSpan.FromMinutes(1));
        var later = (await SendAsync(new AddToWaitlistCommand(new CreateWaitlistRequest { CustomerName = "Later", CustomerPhone = "9876501236", GuestCount = 1 }))).Value;

        var promoted = await SendAsync(new PromoteWaitlistCommand(tableId));

        promoted.IsSuccess.Should().BeTrue(promoted.Error?.Message);
        promoted.Value.Id.Should().Be(fits.Id, "the first party in line that fits");
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Occupied);
        var none = await SendAsync(new PromoteWaitlistCommand(tableId));
        none.IsFailure.Should().BeTrue("no free chair is left for anybody");
        (await SendAsync(new ListWaitlistQuery())).Value.Select(w => w.Id).Should().BeEquivalentTo(new[] { tooBig.Id, later.Id });
    }
}
