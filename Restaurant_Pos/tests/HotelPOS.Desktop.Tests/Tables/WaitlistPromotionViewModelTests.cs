using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Reservations;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Tables;

// FPG wave 2 (BD-32): the reservations screen can seat the longest-waiting party that fits a table's free chairs
// (POST api/reservations/waitlist/promote/{tableId}); the same roles as the server's reservations.manage may use it.
public sealed class WaitlistPromotionViewModelTests
{
    private readonly IReservationsApi _reservations = Substitute.For<IReservationsApi>();
    private readonly IFloorApi _floor = Substitute.For<IFloorApi>();
    private readonly INotificationService _notes = Substitute.For<INotificationService>();

    private ReservationsViewModel Vm(string role)
    {
        _floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto
        {
            ServerTimeUtc = DateTime.UtcNow,
            Sections = new[]
            {
                new TableMapSectionDto
                {
                    Id = 1, Name = "Main", IsActive = true,
                    Tables = new[] { new TableDto { Id = 7, Code = "T07", SectionId = 1, SectionName = "Main", Capacity = 4, IsActive = true } },
                },
            },
        }));
        _reservations.ListAsync(Arg.Any<ReservationQuery>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<PagedResult<ReservationDto>>.Ok(new PagedResult<ReservationDto> { Items = Array.Empty<ReservationDto>() }));
        var session = new AuthSession(new InMemorySecureStore());
        session.Start(TestData.Login("u1", roles: role));
        return new ReservationsViewModel(_reservations, _floor, Substitute.For<IDialogService>(), _notes, session);
    }

    [Theory]
    [InlineData(Roles.Waiter)]
    [InlineData(Roles.Cashier)]
    [InlineData(Roles.Manager)]
    [InlineData(Roles.Admin)]
    public async Task APromotableRole_SeatsTheNextWaitingParty_OnTheChosenTable(string role)
    {
        var vm = Vm(role);
        await vm.LoadAsync();
        _reservations.PromoteWaitlistAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<WaitlistEntryDto>.Ok(
            new WaitlistEntryDto { Id = 3, CustomerName = "Meena", GuestCount = 3, AssignedTableId = 7 }));
        vm.PromoteTableChoices.Select(t => t.Id).Should().Equal(7);
        vm.SelectedPromoteTable = vm.PromoteTableChoices[0];

        vm.CanPromoteWaitlist.Should().BeTrue();
        await vm.PromoteWaitlistCommand.ExecuteAsync(null);

        await _reservations.Received(1).PromoteWaitlistAsync(7, Arg.Any<CancellationToken>());
        _notes.Received(1).Success(Arg.Is<string>(m => m.Contains("Meena") && m.Contains("T07") && m.Contains('3')));
    }

    [Fact]
    public async Task WhenNoWaitingPartyFits_TheServerReasonIsShown_AndNothingElseChanges()
    {
        var vm = Vm(Roles.Waiter);
        await vm.LoadAsync();
        _reservations.PromoteWaitlistAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<WaitlistEntryDto>.Fail(
            ErrorCodes.BusinessRule, "No waiting party fits the 2 free chairs of table T07."));
        vm.SelectedPromoteTable = vm.PromoteTableChoices[0];

        await vm.PromoteWaitlistCommand.ExecuteAsync(null);

        _notes.Received(1).Error("No waiting party fits the 2 free chairs of table T07.", Arg.Any<string?>());
        _notes.DidNotReceive().Success(Arg.Any<string>());
    }

    [Fact]
    public async Task AnEmptyServerMessage_FallsBackToAClearOne()
    {
        var vm = Vm(Roles.Waiter);
        await vm.LoadAsync();
        _reservations.PromoteWaitlistAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<WaitlistEntryDto>.Fail(ErrorCodes.BusinessRule, string.Empty));
        vm.SelectedPromoteTable = vm.PromoteTableChoices[0];

        await vm.PromoteWaitlistCommand.ExecuteAsync(null);

        _notes.Received(1).Error(Arg.Is<string>(m => m.Contains("No waiting party") && m.Contains("T07")), Arg.Any<string?>());
    }

    [Fact]
    public async Task WithoutATableChosen_NothingIsSent()
    {
        var vm = Vm(Roles.Waiter);
        await vm.LoadAsync();

        vm.CanPromoteWaitlist.Should().BeFalse();
        await vm.PromoteWaitlistCommand.ExecuteAsync(null);

        await _reservations.DidNotReceiveWithAnyArgs().PromoteWaitlistAsync(default, default);
    }

    [Fact]
    public async Task ARoleWithoutReservationsManage_CannotPromote_AndTheApiIsNeverCalled()
    {
        var vm = Vm(Roles.Kitchen);
        await vm.LoadAsync();
        vm.SelectedPromoteTable = vm.PromoteTableChoices[0];

        vm.CanManage.Should().BeFalse();
        vm.CanPromoteWaitlist.Should().BeFalse();
        await vm.PromoteWaitlistCommand.ExecuteAsync(null);

        await _reservations.DidNotReceiveWithAnyArgs().PromoteWaitlistAsync(default, default);
    }
}
