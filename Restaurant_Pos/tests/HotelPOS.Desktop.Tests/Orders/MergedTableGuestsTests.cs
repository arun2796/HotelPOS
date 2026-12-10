using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Client UAT 2026-12-09 (merged tables): merged tables and added guests in the Desktop order builder. The chairs come from every joined table (the seats
// already did), a send names physical chair ids (bare numbers meant the primary table only), a held order saves its chair and guest
// change on the server, and the seat chips read "Seat 1" - never "A", the letter of a bill.
public sealed partial class OrderBuilderViewModelTests
{
    private static ChairDto Chair(int tableId, string code, int number, ChairStatus status = ChairStatus.Free, int? orderId = null) =>
        new() { Id = tableId * 100 + number, TableId = tableId, TableCode = code, Number = number, Status = status, ActiveOrderId = orderId };

    // T01 (4 chairs, primary) + T02 (6 chairs, joined to T01) - the client's party of ten.
    private static (TableDto T01, TableDto T02) JoinedPair(int? orderOnT01 = null) => (
        new TableDto
        {
            Id = 1, Code = "T01", Capacity = 4, SeatCodes = new[] { "T01A", "T01B", "T01C", "T01D" },
            Status = orderOnT01 is null ? TableStatus.Available : TableStatus.Ordering,
            Chairs = Enumerable.Range(1, 4).Select(n => Chair(1, "T01", n, orderOnT01 is null ? ChairStatus.Free : ChairStatus.Occupied, orderOnT01)).ToList(),
            MergedTableCodes = new[] { "T02" },
        },
        new TableDto
        {
            Id = 2, Code = "T02", Capacity = 6, MergedIntoTableId = 1, MergedIntoTableCode = "T01", Status = TableStatus.Occupied,
            SeatCodes = new[] { "T02A", "T02B", "T02C", "T02D", "T02E", "T02F" },
            Chairs = Enumerable.Range(1, 6).Select(n => Chair(2, "T02", n)).ToList(),
        });

    private async Task<OrderBuilderViewModel> OpenJoinedAsync(OrderBuilderContext context, int? orderOnT01 = null)
    {
        var (t01, t02) = JoinedPair(orderOnT01);
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto
        {
            Sections = new[] { new TableMapSectionDto { Id = 1, Name = "Ground", Tables = new[] { t01, t02 } } },
        }));
        var cache = Substitute.For<HotelPOS.Desktop.Services.Menu.IMenuCache>();
        cache.Menu.Returns(Menu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<HotelPOS.Contracts.Admin.SettingDto>>.Ok(new List<HotelPOS.Contracts.Admin.SettingDto>()));
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts,
            new HotelPOS.Desktop.Services.Orders.OrderSubmitter(Microsoft.Extensions.Logging.Abstractions.NullLogger<HotelPOS.Desktop.Services.Orders.OrderSubmitter>.Instance),
            _navigation, _dialogs, Substitute.For<HotelPOS.Desktop.Services.Ui.INotificationService>(), _preferences, floor);
        await vm.OnNavigatedToAsync(context);
        return vm;
    }

    [Fact]
    public async Task NewOrderOnJoinedTables_OffersEveryTablesChairs_NamedByTable_AndTenGuestsTakeAllTen()
    {
        var vm = await OpenJoinedAsync(new OrderBuilderContext(1, "T01", OrderBuilderMode.NewOrder, 10));

        vm.ShowChairPicker.Should().BeTrue();
        vm.ChairPicks.Select(c => c.Text).Should().Equal("T01-C1", "T01-C2", "T01-C3", "T01-C4", "T02-C1", "T02-C2", "T02-C3", "T02-C4", "T02-C5", "T02-C6");
        vm.ChairPicks.Should().OnlyContain(c => c.IsSelected, "ten guests on ten chairs");
        vm.ChairPicks.Select(c => c.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task SendOnJoinedTables_NamesPhysicalChairIds_SoT02C1IsNeverReadAsT01C1()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1, OrderNumber = 1001, Status = OrderStatus.Submitted }));
        var vm = await OpenJoinedAsync(new OrderBuilderContext(1, "T01", OrderBuilderMode.NewOrder, 2));
        // The waiter seats the two guests on T02 only.
        foreach (var pick in vm.ChairPicks)
        {
            pick.IsSelected = pick.Text is "T02-C1" or "T02-C2";
        }

        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);
        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateAsync(
            Arg.Is<CreateOrderRequest>(r => r.TableId == 1 && r.GuestCount == 2 && r.ChairIds.SequenceEqual(new[] { 201, 202 }) && r.ChairNumbers.Count == 0),
            Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UnpickedChairs_StayFree_AndTheGuestCountFollowsTheChairsPicked()
    {
        var vm = await OpenJoinedAsync(new OrderBuilderContext(1, "T01", OrderBuilderMode.NewOrder, 4));

        vm.ChairPicks.Where(c => c.IsSelected).Select(c => c.Text).Should().Equal("T01-C1", "T01-C2", "T01-C3", "T01-C4");
        vm.ChairPicks.Single(c => c.Text == "T02-C3").IsSelected = true;

        vm.GuestCount.Should().Be(5);
        vm.ChairPicks.Count(c => !c.IsSelected).Should().Be(5, "joining tables never takes every chair");
    }

    [Fact]
    public async Task SeatChips_AreSeatNumbers_NamedByTableWhenJoined_NeverBillLetters()
    {
        var vm = await OpenJoinedAsync(new OrderBuilderContext(1, "T01", OrderBuilderMode.NewOrder, 10));

        vm.SeatPicks.Select(p => p.Label).Should().StartWith(new[] { "T01 Seat 1", "T01 Seat 2" }).And.Contain("T02 Seat 6");
        vm.SeatPicks.Should().NotContain(p => p.Label.Length == 1, "a lone letter reads like Bill A");
        new SeatPickViewModel("T05A").Label.Should().Be("Seat 1");
        new SeatPickViewModel("T05A").ToolTipText.Should().Contain("not a bill");
    }

    // The held order (draft) of four guests on T01; T02 was joined since. Ten guests now: the save takes T02's six chairs for this same
    // order on the server (with the guest count), then saves the dishes with the new row version - one order, never a second.
    [Fact]
    public async Task HeldOrder_MoreGuestsAfterAMerge_SavesTheChairsAndGuestCount_ThenTheDishes()
    {
        var held = new OrderDetailDto
        {
            Id = 7, OrderNumber = 1007, TableId = 1, TableCode = "T01", Status = OrderStatus.Draft, RowVersion = "RV1", GuestCount = 4, CanModify = true, BillLetter = "A",
            Chairs = Enumerable.Range(1, 4).Select(n => new OrderChairDto { ChairId = 100 + n, ChairNumber = n, TableId = 1, TableCode = "T01", IsActive = true }).ToList(),
            Items = new[] { new OrderItemDto { Id = 1, MenuItemId = 20, ItemName = "Butter Naan", Quantity = 4, UnitPrice = 50m, Status = OrderItemStatus.Draft } },
        };
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(held));
        _orders.ChangeChairsAsync(7, Arg.Any<ChangeOrderChairsRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(held with { RowVersion = "RV2", GuestCount = 10 }));
        _orders.ReplaceItemsAsync(7, Arg.Any<ReplaceOrderItemsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(held with { RowVersion = "RV3" }));
        var vm = await OpenJoinedAsync(new OrderBuilderContext(1, "T01", OrderBuilderMode.EditDraft, 4, OrderId: 7, OrderNumber: 1007), orderOnT01: 7);

        vm.ShowChairPicker.Should().BeTrue("a held order may seat more guests");
        vm.ChairPicks.Where(c => c.IsSelected).Select(c => c.Text).Should().Equal("T01-C1", "T01-C2", "T01-C3", "T01-C4");
        vm.ChairPicks.Where(c => c.IsOwn).Should().HaveCount(4);
        vm.GuestInputText = "10";
        vm.ChairPicks.Should().OnlyContain(c => c.IsSelected);

        await vm.SaveDraftCommand.ExecuteAsync(null);

        NSubstitute.Received.InOrder(() =>
        {
            _orders.ChangeChairsAsync(7, Arg.Is<ChangeOrderChairsRequest>(r =>
                r.AddChairIds.OrderBy(id => id).SequenceEqual(new[] { 201, 202, 203, 204, 205, 206 }) && r.RemoveChairIds.Count == 0
                && r.GuestCount == 10 && r.RowVersion == "RV1"), Arg.Any<CancellationToken>());
            _orders.ReplaceItemsAsync(7, Arg.Is<ReplaceOrderItemsRequest>(r => r.RowVersion == "RV2"), Arg.Any<CancellationToken>());
        });
        await _orders.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default);
    }

    [Fact]
    public async Task HeldOrder_UnchangedChairs_SendsNoChairChange()
    {
        var held = new OrderDetailDto
        {
            Id = 7, OrderNumber = 1007, TableId = 1, TableCode = "T01", Status = OrderStatus.Draft, RowVersion = "RV1", GuestCount = 4, CanModify = true,
            Chairs = Enumerable.Range(1, 4).Select(n => new OrderChairDto { ChairId = 100 + n, ChairNumber = n, TableId = 1, TableCode = "T01", IsActive = true }).ToList(),
            Items = new[] { new OrderItemDto { Id = 1, MenuItemId = 20, ItemName = "Butter Naan", Quantity = 1, UnitPrice = 50m, Status = OrderItemStatus.Draft } },
        };
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(held));
        _orders.ReplaceItemsAsync(7, Arg.Any<ReplaceOrderItemsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(held with { RowVersion = "RV2" }));
        var vm = await OpenJoinedAsync(new OrderBuilderContext(1, "T01", OrderBuilderMode.EditDraft, 4, OrderId: 7, OrderNumber: 1007), orderOnT01: 7);

        await vm.SaveDraftCommand.ExecuteAsync(null);

        await _orders.DidNotReceiveWithAnyArgs().ChangeChairsAsync(default, default!, default);
        await _orders.Received(1).ReplaceItemsAsync(7, Arg.Is<ReplaceOrderItemsRequest>(r => r.RowVersion == "RV1"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ContinueOrder_OnJoinedTables_NeverOffersChairs()
    {
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 7, Status = OrderStatus.Submitted }));
        var vm = await OpenJoinedAsync(new OrderBuilderContext(1, "T01", OrderBuilderMode.AppendItems, 4, OrderId: 7, OrderNumber: 1007), orderOnT01: 7);

        vm.ShowChairPicker.Should().BeFalse("adding dishes never seats anybody; Add guests on the table screen does");
    }
}
