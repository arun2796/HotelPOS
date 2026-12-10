using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 4 Task 4: a new dine-in order holds real chairs. On a table other guests already sit at, the chairs they hold
// (or that a paid group still occupies) show their state and cannot be picked; the party gets the lowest free ones.
public sealed partial class OrderBuilderViewModelTests
{
    private static TableDto SharedTable() => new()
    {
        Id = 5,
        Code = "T05",
        Capacity = 4,
        Chairs = new[]
        {
            new ChairDto { Id = 51, TableId = 5, TableCode = "T05", Number = 1, Status = ChairStatus.Occupied, BillLetter = "A" },
            new ChairDto { Id = 52, TableId = 5, TableCode = "T05", Number = 2, Status = ChairStatus.PaidSeated },
            new ChairDto { Id = 53, TableId = 5, TableCode = "T05", Number = 3, Status = ChairStatus.Free },
            new ChairDto { Id = 54, TableId = 5, TableCode = "T05", Number = 4, Status = ChairStatus.Free },
        },
    };

    private async Task<OrderBuilderViewModel> OpenWithFloorAsync(TableDto table, OrderBuilderContext? context = null)
    {
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto
        {
            Sections = new[] { new TableMapSectionDto { Id = 1, Name = "Ground", Tables = new[] { table } } },
        }));
        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(Menu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts,
            new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs, Substitute.For<INotificationService>(), _preferences, floor);
        await vm.OnNavigatedToAsync(context ?? new OrderBuilderContext(5, "T05", OrderBuilderMode.NewOrder, 2));
        return vm;
    }

    [Fact]
    public async Task NewOrderOnSharedTable_ShowsOccupiedChairsDisabled()
    {
        var vm = await OpenWithFloorAsync(SharedTable());

        vm.ShowChairPicker.Should().BeTrue();
        vm.ChairPicks.Select(c => (c.Label, c.IsSelectable)).Should().Equal(("T05-C1", false), ("T05-C2", false), ("T05-C3", true), ("T05-C4", true));
        vm.ChairPicks[0].ToolTipText.Should().Contain("Occupied").And.Contain("bill A");
        vm.ChairPicks[1].ToolTipText.Should().Contain("Paid, still seated");
        vm.ChairPicks.Where(c => c.IsSelected).Select(c => c.Number).Should().Equal(new[] { 3, 4 }, "two guests get the two free chairs");
    }

    [Fact]
    public async Task TheSendCarriesTheChosenChairs()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1, OrderNumber = 1001, Status = OrderStatus.Submitted }));
        var vm = await OpenWithFloorAsync(SharedTable());
        vm.ChairPicks[3].IsSelected = false;
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateAsync(
            Arg.Is<CreateOrderRequest>(r => r.TableId == 5 && r.ChairIds.SequenceEqual(new[] { 53 }) && r.ChairNumbers.Count == 0),
            Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChangingTheGuestCount_ReselectsFreeChairs_UntilTheWaiterChoosesHerself()
    {
        var vm = await OpenWithFloorAsync(SharedTable());

        vm.GuestCount = 1;
        vm.ChairPicks.Where(c => c.IsSelected).Select(c => c.Number).Should().Equal(3);

        vm.ChairPicks[3].IsSelected = true;
        vm.GuestCount = 2;
        vm.ChairPicks.Where(c => c.IsSelected).Select(c => c.Number).Should().Equal(3, 4);
        vm.GuestCount = 1;
        vm.ChairPicks.Where(c => c.IsSelected).Select(c => c.Number).Should().Equal(new[] { 3, 4 }, "her own choice is not overwritten");
    }

    [Fact]
    public async Task AChairTakenFirst_KeepsTheCart_NamesTheChair_AndReloadsTheChairs()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.ChairConflict, "Chair T05-C3 was just taken. Pick another."));
        var vm = await OpenWithFloorAsync(SharedTable());
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Be("Chair T05-C3 was just taken. Pick another.");
        vm.Cart.Should().ContainSingle();
    }

    [Fact]
    public async Task AppendingToAnOrder_ShowsNoChairPicker()
    {
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 7 }));
        var vm = await OpenWithFloorAsync(SharedTable(), new OrderBuilderContext(5, "T05", OrderBuilderMode.AppendItems, 2, OrderId: 7, OrderNumber: 1007));

        vm.ShowChairPicker.Should().BeFalse();
        vm.ChairPicks.Should().BeEmpty();
    }
}
