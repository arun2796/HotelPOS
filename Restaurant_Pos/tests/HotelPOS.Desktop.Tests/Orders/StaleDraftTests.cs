using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 6 Task 2 (DRF-005): a draft written for an earlier party is never restored into a new party's builder without asking.
public sealed partial class OrderBuilderViewModelTests
{
    private async Task<OrderBuilderViewModel> OpenOnTableWithStampAsync(string stamp)
    {
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto
        {
            Sections = new[] { new TableMapSectionDto { Id = 1, Name = "Ground", Tables = new[] { new TableDto { Id = 5, Code = "T05", Capacity = 4, OccupancyStamp = stamp } } } },
        }));
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(Menu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts,
            new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs, Substitute.For<INotificationService>(), _preferences, floor);
        await vm.OnNavigatedToAsync(_context);
        return vm;
    }

    private void SeedLunchDraft(string? stamp, Guid? pendingKey = null) => _drafts.Save(new LocalDraft
    {
        Key = DraftKey.DineInNew(0, 5), TableId = 5, TableCode = "T05", Mode = OrderBuilderMode.NewOrder, GuestCount = 2, OccupancyStamp = stamp, PendingKey = pendingKey,
        Lines = new[] { new DraftLine { MenuItemId = 20, Name = "Butter Naan", UnitPrice = 50m, Quantity = 1 } },
    });

    [Fact]
    public async Task DraftFromPreviousParty_IsNotAutoRestored_AndCanBeDiscarded()
    {
        SeedLunchDraft("o1");
        _dialogs.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        var vm = await OpenOnTableWithStampAsync("o2");

        await _dialogs.Received(1).ConfirmAsync(Arg.Any<string>(), Arg.Is<string>(m => m.Contains("previous party")), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>());
        vm.Cart.Should().BeEmpty("the lunch cart is not the dinner party's");
        _drafts.Load(DraftKey.DineInNew(0, 5)).Should().BeNull("the waiter chose to discard it");
    }

    [Fact]
    public async Task DraftFromPreviousParty_CanBeKept_AndThenBelongsToTheNewParty()
    {
        SeedLunchDraft("o1");
        _dialogs.ConfirmAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);

        var vm = await OpenOnTableWithStampAsync("o2");

        vm.Cart.Should().ContainSingle().Which.Name.Should().Be("Butter Naan");
        _drafts.Load(DraftKey.DineInNew(0, 5))!.OccupancyStamp.Should().Be("o2");
    }

    [Fact]
    public async Task DraftOfTheSameParty_IsRestoredWithoutAsking()
    {
        SeedLunchDraft("o1");

        var vm = await OpenOnTableWithStampAsync("o1");

        vm.Cart.Should().ContainSingle();
        await _dialogs.DidNotReceiveWithAnyArgs().ConfirmAsync(default!, default!, default!, default!, default);
    }

    [Fact]
    public async Task AnUnconfirmedSend_IsNeverTreatedAsStale()
    {
        SeedLunchDraft("o1", pendingKey: Guid.NewGuid());

        var vm = await OpenOnTableWithStampAsync("o2");

        vm.Cart.Should().ContainSingle("a send that may have reached the kitchen stays with its key");
        await _dialogs.DidNotReceiveWithAnyArgs().ConfirmAsync(default!, default!, default!, default!, default);
        _drafts.Load(DraftKey.DineInNew(0, 5))!.PendingKey.Should().NotBeNull();
    }

    [Fact]
    public async Task ANewDraft_RemembersWhichPartyItWasStartedFor()
    {
        var vm = await OpenOnTableWithStampAsync("o7");

        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        _drafts.Load(DraftKey.DineInNew(0, 5))!.OccupancyStamp.Should().Be("o7");
    }
}
