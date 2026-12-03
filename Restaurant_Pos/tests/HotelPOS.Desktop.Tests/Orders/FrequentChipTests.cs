using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 19 wave B: the Frequent chip (what this waiter's section orders most, from the server) and the Favourites chip (pinned first, then most
// ordered on this terminal) of the order builder.
public sealed partial class OrderBuilderViewModelTests
{
    private async Task<OrderBuilderViewModel> OpenWithFrequentAsync(IFloorApi floor)
    {
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(CounterMenu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<HotelPOS.Contracts.Floor.TableMapDto>.Fail("X", "none"));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts, new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs,
            Substitute.For<INotificationService>(), _preferences, floor);
        await vm.OnNavigatedToAsync(_context);
        return vm;
    }

    [Fact]
    public async Task TheFrequentChip_ListsTheServersMostOrderedItems_MostOrderedFirst_AndIsFirstWhenThereAreNoFavourites()
    {
        var floor = Substitute.For<IFloorApi>();
        floor.GetFrequentItemsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<FrequentItemDto>>.Ok(new List<FrequentItemDto>
        {
            new() { MenuItemId = 31, Quantity = 4 },
            new() { MenuItemId = 10, Quantity = 9 },
            new() { MenuItemId = 999, Quantity = 50 },
        }));

        var vm = await OpenWithFrequentAsync(floor);

        vm.Categories[0].Name.Should().Be(OrderBuilderViewModel.FrequentName);
        vm.SelectedCategory = vm.Categories[0];
        vm.Items.Select(i => i.Item.Id).Should().Equal(10, 31);
    }

    [Fact]
    public async Task WithoutFrequentData_NoFrequentChipIsShown_AndTheBuilderStillOpens()
    {
        var floor = Substitute.For<IFloorApi>();
        floor.GetFrequentItemsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<FrequentItemDto>>.Fail("X", "older server"));

        var vm = await OpenWithFrequentAsync(floor);

        vm.Categories.Select(c => c.Name).Should().NotContain(OrderBuilderViewModel.FrequentName);
        vm.Categories.Should().NotBeEmpty();
    }

    [Fact]
    public async Task TheFavouritesChip_PutsPinnedItemsFirst_ThenTheMostOrderedOnThisTerminal()
    {
        _preferences.PinnedItemIds = new List<int> { 31 };
        _preferences.ItemOrderCounts = new Dictionary<int, int> { [10] = 5, [30] = 8, [31] = 100 };
        var floor = Substitute.For<IFloorApi>();
        floor.GetFrequentItemsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<FrequentItemDto>>.Ok(new List<FrequentItemDto>()));

        var vm = await OpenWithFrequentAsync(floor);

        vm.Categories[0].Name.Should().Be(OrderBuilderViewModel.FavouritesName);
        vm.SelectedCategory = vm.Categories[0];
        vm.Items.Select(i => i.Item.Id).Should().Equal(31, 30, 10);
    }
}
