using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// UAT-03/05 on Windows: continuing a sent delivery shows its customer and adds the items to the SAME order (one new KOT batch); nothing asks
// for the delivery details again and no new order is created.
public sealed partial class OrderBuilderViewModelTests
{
    [Fact]
    public async Task UAT05_ContinuingASentDelivery_ShowsTheCustomer_AndAppendsToTheSameOrder()
    {
        var sent = new OrderDetailDto
        {
            Id = 31, OrderNumber = 1031, OrderType = OrderType.Delivery, Status = OrderStatus.Preparing, TableCode = "DL-1031", GuestCount = 1, WaiterId = 7, WaiterName = "Arun",
            CanModify = true, RowVersion = "RV1", CustomerName = "Priya", CustomerPhone = "9876543210", DeliveryAddress = "12 Gandhi Road",
        };
        _orders.GetAsync(31, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(sent));
        _orders.AppendItemsAsync(31, Arg.Any<AppendOrderItemsRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(sent));

        var vm = await OpenAsync(context: OrderNavigation.ContinueContext(31, 1031, OrderType.Delivery, OrderStatus.Preparing, null, "DL-1031", 1));

        vm.Title.Should().Be("Delivery · Adding to order #1031");
        vm.AppendCustomerText.Should().Be("Delivery · Priya · 9876543210 · 12 Gandhi Road");
        vm.AddItemCommand.Execute(vm.Items.First(i => !i.IsSoldOut));
        if (vm.Picker is { } picker)
        {
            foreach (var group in picker.Groups.Where(g => !g.IsSatisfied))
            {
                vm.ToggleOptionCommand.Execute(group.Options[0]);
            }

            vm.ConfirmPickerCommand.Execute(null);
        }

        vm.Cart.Should().NotBeEmpty();
        await vm.SendCommand.ExecuteAsync(null);

        vm.IsDeliveryDetailsOpen.Should().BeFalse("the customer is never asked again");
        await _orders.Received(1).AppendItemsAsync(31, Arg.Any<AppendOrderItemsRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _orders.DidNotReceive().CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _navigation.DidNotReceive().NavigateToAsync(ModuleRegistry.Tables, Arg.Any<object?>());
    }
}
