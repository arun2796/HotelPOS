using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Reservations.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Application.Tests.Floor;

// Final gap closure (owner chair scenarios, real PostgreSQL): one test per scenario of the owner's list, in plain words. The
// mechanisms are covered deeper in the Phase 4 files; these name the business scenarios so a regression reads like the spec.
public class ChairScenarioTests : FloorGroupTestBase
{
    public ChairScenarioTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<OrderDetailDto> GroupWithQuantityAsync(Venue v, int tableId, int[] chairs, int quantity)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var created = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = chairs.Length,
            ChairNumbers = chairs,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = quantity } },
            Submit = true,
        }));
        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        return created.Value;
    }

    [Fact]
    public async Task OneTable_ThreeIndependentCustomerGroups()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];

        var a = await GroupWithQuantityAsync(v, tableId, new[] { 1, 2 }, 1);
        var b = await GroupWithQuantityAsync(v, tableId, new[] { 3 }, 2);
        var c = await GroupWithQuantityAsync(v, tableId, new[] { 4 }, 3);

        new[] { a.Id, b.Id, c.Id }.Distinct().Should().HaveCount(3, "each group has an order and a bill of its own");
        new[] { a.BillLetter, b.BillLetter, c.BillLetter }.Should().OnlyHaveUniqueItems();
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Occupied);
        (await TableAsync(tableId)).GuestCount.Should().Be(4);
    }

    [Fact]
    public async Task ConcurrentSelectionOfTheSameChair_OneWins_TheOtherGetsChairConflictNamingTheChair()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var gate = new TaskCompletionSource();
        var first = Task.Run(async () => { await gate.Task; return await TryGroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: false); });
        var second = Task.Run(async () => { await gate.Task; return await TryGroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: false); });
        gate.SetResult();

        var results = await Task.WhenAll(first, second);

        results.Count(r => r.IsSuccess).Should().Be(1);
        var loser = results.Single(r => r.IsFailure).Error!;
        loser.Code.Should().Be(ErrorCodes.ChairConflict);
        loser.Message.Should().Contain("T01-C2");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task OccupiedChairs_CannotBeReused()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);

        var reuse = await TryGroupAsync(v, tableId, new[] { 2, 3 }, guests: 2, submit: false);

        reuse.IsFailure.Should().BeTrue();
        reuse.Error!.Code.Should().Be(ErrorCodes.ChairConflict);
        reuse.Error.Message.Should().Contain("T01-C2").And.NotContain("T01-C3");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task FreeChairs_RemainSelectable_WhileOthersAreTaken()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);

        (await TryGroupAsync(v, tableId, new[] { 4 }, guests: 1, submit: false)).IsSuccess.Should().BeTrue();
        (await TryGroupAsync(v, tableId, new[] { 2, 3 }, guests: 2, submit: true)).IsSuccess.Should().BeTrue();

        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Occupied);
    }

    [Fact]
    public async Task GroupSpecificOrderSelection_EachGroupSeesItsOwnOrder()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupWithQuantityAsync(v, tableId, new[] { 1, 2 }, 1);
        var b = await GroupWithQuantityAsync(v, tableId, new[] { 3, 4 }, 3);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var seenA = (await SendAsync(new GetOrderQuery(a.Id))).Value;
        var seenB = (await SendAsync(new GetOrderQuery(b.Id))).Value;

        seenA.ChairNumbers.Should().Equal(1, 2);
        seenA.Items.Sum(i => i.Quantity).Should().Be(1);
        seenB.ChairNumbers.Should().Equal(3, 4);
        seenB.Items.Sum(i => i.Quantity).Should().Be(3);
        seenA.Id.Should().NotBe(seenB.Id);
    }

    [Fact]
    public async Task PartialDeparture_OneGroupLeaves_OthersKeepTheirChairsAndOrders()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var b = await GroupAsync(v, tableId, new[] { 3, 4 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Occupied);
        (await LinksAsync(b.Id)).Should().OnlyContain(l => l.IsActive);
        (await SendAsync(new GetOrderQuery(b.Id))).Value.Status.Should().Be(OrderStatus.Submitted);
        (await TableAsync(tableId)).Status.Should().NotBe(TableStatus.Available);
    }

    [Fact]
    public async Task ReservationSeating_PartyTakesExactlyItsBookedChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        AsManager(v);
        var booked = (await SendAsync(new CreateReservationCommand(new CreateReservationRequest
        {
            TableId = tableId, CustomerName = "Menon", CustomerPhone = "9876501234", PartySize = 2,
            StartTimeUtc = Clock.UtcNow.AddMinutes(10), EndTimeUtc = Clock.UtcNow.AddHours(2), ChairNumbers = new[] { 3, 4 },
        }))).Value;

        var seated = await SendAsync(new SeatReservationCommand(booked.Id, new SeatReservationRequest { RowVersion = booked.RowVersion }));

        seated.IsSuccess.Should().BeTrue(seated.Error?.Message);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Occupied);
    }

    [Fact]
    public async Task WaitingListSeating_PartyTakesFreeChairsOfTheChosenTable()
    {
        var v = await VenueAsync(2);
        AsManager(v);
        var entry = (await SendAsync(new AddToWaitlistCommand(new CreateWaitlistRequest { CustomerName = "Das", CustomerPhone = "9876501234", GuestCount = 4 }))).Value;

        (await SendAsync(new SeatWaitlistEntryCommand(entry.Id, new SeatWaitlistRequest { TableId = v.Tables[1] }))).IsSuccess.Should().BeTrue();

        (await ChairStatusesAsync(v.Tables[1])).Should().OnlyContain(s => s == ChairStatus.Occupied);
        (await ChairStatusesAsync(v.Tables[0])).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public async Task PaidCustomers_RemainSeated_NoTimerFreesThem_OnlyDepartedDoes()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);

        Clock.Advance(TimeSpan.FromHours(12));
        await SendAsync(new ExpireDraftHoldsCommand());

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Free, ChairStatus.Free);
        (await TryGroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false)).Error!.Code.Should().Be(ErrorCodes.ChairConflict);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public async Task Cleaning_DepartedChairsAreCleanedBeforeReuse()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await SetSettingAsync(SettingKeys.FloorCleaningRequired, "true");
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        (await TryGroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false)).IsFailure.Should().BeTrue("a chair being wiped is not free");
        var ids = new[] { await ChairIdAsync(tableId, 1), await ChairIdAsync(tableId, 2) };
        (await SendAsync(new MarkChairsCleanCommand(tableId, ids))).IsSuccess.Should().BeTrue();

        (await TryGroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ChairRelease_OnlyTheLeavingGuestsChairIsFreed()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2, 3 }, guests: 3, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var left = await SendAsync(new ChangeOrderChairsCommand(a.Id, Array.Empty<int>(), new[] { await ChairIdAsync(tableId, 3) }, ChairReleaseReason.Left, a.RowVersion));

        left.IsSuccess.Should().BeTrue(left.Error?.Message);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
        (await TryGroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: false)).IsSuccess.Should().BeTrue("the freed chair is selectable again");
    }
}
