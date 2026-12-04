using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 6 Task 5 (DRF-003, ORD-003): a held order (a server draft) is edited with ReplaceItems and sent with Submit, never appended to.
// The desktop builder already worked this way (EditDraft mode) without a test; these pin it next to the phone's new behaviour.
public sealed partial class OrderBuilderViewModelTests
{
    private static OrderDetailDto Held(params OrderItemDto[] items) => new()
    {
        Id = 7, OrderNumber = 1007, TableId = 5, TableCode = "T05", Status = OrderStatus.Draft, RowVersion = "RV1", GuestCount = 2, CanModify = true, Items = items,
    };

    private static OrderBuilderContext HeldContext() => new(5, "T05", OrderBuilderMode.EditDraft, 2, OrderId: 7, OrderNumber: 1007);

    private void ServeHeld(OrderDetailDto held)
    {
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(held));
        _orders.ReplaceItemsAsync(7, Arg.Any<ReplaceOrderItemsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(held with { RowVersion = "RV2" }));
        _orders.SubmitAsync(7, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(held with { Status = OrderStatus.Submitted }));
    }

    [Fact]
    public async Task ResumeHeldOrder_SendsViaReplaceThenSubmit_NeverAppend()
    {
        ServeHeld(Held(new OrderItemDto { Id = 1, MenuItemId = 20, ItemName = "Butter Naan", Quantity = 2, UnitPrice = 50m, Status = OrderItemStatus.Draft }));
        var vm = await OpenAsync(context: HeldContext());
        vm.Cart.Should().ContainSingle().Which.Quantity.Should().Be(2, "the held items are loaded from the server");

        await vm.SendCommand.ExecuteAsync(null);

        NSubstitute.Received.InOrder(() =>
        {
            _orders.ReplaceItemsAsync(7, Arg.Is<ReplaceOrderItemsRequest>(r => r.RowVersion == "RV1" && r.Items.Single().MenuItemId == 20 && r.Items.Single().Quantity == 2), Arg.Any<CancellationToken>());
            _orders.SubmitAsync(7, Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        });
        await _orders.DidNotReceiveWithAnyArgs().AppendItemsAsync(default, default!, default, default);
        _drafts.List(0).Should().BeEmpty();
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Tables, 5);
    }

    [Fact]
    public async Task LockChairsThenSend_SubmitsTheDraft()
    {
        // Seating a party makes an empty server draft; the items are added in the builder opened on it.
        ServeHeld(Held());
        var vm = await OpenAsync(context: HeldContext());
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).ReplaceItemsAsync(7, Arg.Is<ReplaceOrderItemsRequest>(r => r.Items.Single().MenuItemId == 20), Arg.Any<CancellationToken>());
        await _orders.Received(1).SubmitAsync(7, Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _orders.DidNotReceiveWithAnyArgs().AppendItemsAsync(default, default!, default, default);
    }

    [Fact]
    public async Task HeldOrder_SaveDraft_KeepsItHeld_WithoutSubmitting()
    {
        ServeHeld(Held());
        var vm = await OpenAsync(context: HeldContext());
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.SaveDraftCommand.ExecuteAsync(null);

        await _orders.Received(1).ReplaceItemsAsync(7, Arg.Any<ReplaceOrderItemsRequest>(), Arg.Any<CancellationToken>());
        await _orders.DidNotReceiveWithAnyArgs().SubmitAsync(default, default, default);
    }
}
