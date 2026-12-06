using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Menu;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;
using Microsoft.Extensions.Logging.Abstractions;

namespace HotelPOS.Desktop.Tests.Orders;

// Owner trial 2026-12-06: the menu was imported while the desktop was running; Takeaway stayed blank until the app was restarted,
// because the order builder only fetched the menu when it had none. Every open now re-checks the server for a newer version.
public sealed partial class OrderBuilderViewModelTests
{
    private async Task<(OrderBuilderViewModel Vm, IMenuCache Cache)> OpenWithCacheAsync(MenuDto? cached)
    {
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(cached);
        cache.RefreshAsync().Returns(true);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<HotelPOS.Contracts.Floor.TableMapDto>.Fail("X", "none"));
        floor.GetFrequentItemsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<FrequentItemDto>>.Fail("X", "none"));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts, new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs,
            Substitute.For<INotificationService>(), _preferences, floor);
        await vm.OnNavigatedToAsync(_context);
        return (vm, cache);
    }

    [Fact]
    public async Task OpeningTheBuilder_WithAMenuAlreadyCached_StillAsksTheServerForANewerVersion()
    {
        var (_, cache) = await OpenWithCacheAsync(CounterMenu);

        await cache.Received(1).RefreshAsync();
    }

    [Fact]
    public async Task AnEmptyMenu_ShowsTheEmptyMessage_AndANewerMenuReplacesIt()
    {
        var empty = new MenuDto { Version = 1 };
        var (vm, cache) = await OpenWithCacheAsync(empty);

        vm.IsMenuEmpty.Should().BeTrue("a new install has no dishes yet and must say so");
        vm.Categories.Where(c => c.Id > 0).Should().BeEmpty();

        cache.Menu.Returns(CounterMenu);
        await vm.RefreshMenuCommand.ExecuteAsync(null);

        vm.IsMenuEmpty.Should().BeFalse();
        vm.Categories.Should().NotBeEmpty("Refresh shows the dishes added since the builder opened");
    }
}
