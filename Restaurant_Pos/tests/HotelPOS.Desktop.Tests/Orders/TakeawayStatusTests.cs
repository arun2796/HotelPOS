using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Realtime;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Client UAT 2026-12-09 (P1): a new takeaway was billed on every send, so it read "Bill requested" instead of "Sent to kitchen".
public sealed partial class OrderBuilderViewModelTests
{
    private static readonly OrderBuilderContext NewTakeaway = new(null, string.Empty, OrderBuilderMode.NewOrder, 1, OrderType: OrderType.Takeaway);

    [Fact]
    public async Task NewTakeaway_DefaultsToSendToKitchen_AndNeverRequestsABill()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 9, OrderNumber = 1009, OrderType = OrderType.Takeaway, Status = OrderStatus.Submitted }));
        var vm = await OpenAsync(context: NewTakeaway);
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        vm.SendText.Should().Be("Send to kitchen");
        vm.BillOnSend.Should().BeFalse();
        vm.CanBillAndSend.Should().BeTrue("billing with the send is offered as its own button");

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateAsync(Arg.Is<CreateOrderRequest>(r => r.Submit && r.OrderType == OrderType.Takeaway), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _orders.DidNotReceive().RequestBillAsync(Arg.Any<int>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>());
    }

    [Theory]
    [InlineData(OrderType.Takeaway)]
    [InlineData(OrderType.Delivery)]
    public async Task BillAndSend_IsTheExplicitChoice_ThatGeneratesTheBill(OrderType channel)
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 9, OrderNumber = 1009, OrderType = channel, Status = OrderStatus.Submitted }));
        _orders.RequestBillAsync(9, Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>())
            .Returns(ApiResult<BillDetailDto>.Ok(new BillDetailDto { Id = 77, BillNumber = 5 }));
        var vm = await OpenAsync(context: NewTakeaway with { OrderType = channel });
        if (channel == OrderType.Delivery)
        {
            vm.CustomerName = "Meena";
            vm.CustomerPhone = "9876500011";
            vm.DeliveryAddress = "12 Gandhi Road";
        }

        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);

        await vm.BillAndSendCommand.ExecuteAsync(null);

        await _orders.Received(1).RequestBillAsync(9, Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>());
        vm.BillOnSend.Should().BeFalse("the choice lasts for that one send");
    }

    [Fact]
    public async Task DineIn_HasNoBillAndSend()
    {
        var vm = await OpenAsync();
        vm.CanBillAndSend.Should().BeFalse();
        vm.SendText.Should().Be("Send to kitchen");
    }
}

public sealed class OrderStatusRowTests
{
    private static OrderSummaryDto PaidTakeawayStillCooking() => new()
    {
        Id = 4,
        OrderNumber = 1004,
        OrderType = OrderType.Takeaway,
        TableCode = "TA-1004",
        CustomerName = "Ravi",
        CustomerPhone = "98765",
        Status = OrderStatus.Paid,
        KitchenStatus = KitchenOrderStatus.Preparing,
        TicketCount = 2,
        OpenTicketCount = 1,
        FulfillmentState = OrderFulfillmentState.Pending,
        PaymentState = OrderPaymentState.Paid,
        ApproxTotal = 250m,
        BillTotal = 262.5m,
        PaidAmount = 262.5m,
        CreatedAtUtc = DateTime.UtcNow.AddMinutes(-12),
        SubmittedAtUtc = DateTime.UtcNow.AddMinutes(-12),
    };

    [Fact]
    public void APaidOrderStillCooking_ShowsKitchenAndPaymentSeparately_AndTheBillTotal()
    {
        var row = OrderRow.Create(PaidTakeawayStillCooking(), DateTime.UtcNow);

        row.KitchenDisplay.Label.Should().Be("Preparing");
        row.PaymentDisplay.Label.Should().Be("Paid");
        row.ChannelDisplay.Label.Should().Be("Takeaway");
        row.TotalText.Should().Contain("262.50", "the bill total, not the items' estimate");
        row.CustomerText.Should().Be("Ravi · 98765");
        row.HasBalance.Should().BeFalse();
    }

    [Fact]
    public void BillIsOfferedOnlyWhileMoneyIsOwed_HandoverOnlyForReadyPackedFood()
    {
        var paid = PaidTakeawayStillCooking();
        OrderListActions.MayBill(paid).Should().BeFalse("a paid order that is still cooking has nothing to bill");
        OrderListActions.MayBill(paid with { Status = OrderStatus.Billed, PaymentState = OrderPaymentState.PartiallyPaid, PaidAmount = 100m, BalanceDue = 162.5m }).Should().BeTrue();
        OrderListActions.MayBill(paid with { Status = OrderStatus.Submitted, PaymentState = OrderPaymentState.Unpaid, BillTotal = null }).Should().BeTrue();

        OrderListActions.MayHandOver(paid).Should().BeFalse("nothing is ready yet");
        OrderListActions.MayHandOver(paid with { ReadyTicketCount = 1 }).Should().BeTrue();
        OrderListActions.MayHandOver(paid with { OrderType = OrderType.DineIn, ReadyTicketCount = 1 }).Should().BeFalse("a dine-in is served by its waiter");
        OrderListActions.HasReceipt(paid).Should().BeTrue();
    }

    [Fact]
    public void Handover_HandsOverEveryReadyTicket()
    {
        var orders = Substitute.For<IOrdersApi>();
        var kitchen = Substitute.For<IKitchenApi>();
        orders.GetAsync(4, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
        {
            Id = 4,
            Tickets = new[]
            {
                new OrderTicketDto { Id = 41, TicketNumber = "1004-1", Status = KitchenOrderStatus.Completed },
                new OrderTicketDto { Id = 42, TicketNumber = "1004-2", Status = KitchenOrderStatus.Ready },
            },
        }));
        kitchen.HandoverAsync(42, null, Arg.Any<CancellationToken>()).Returns(ApiResult<HotelPOS.Contracts.Kitchen.KitchenTicketDto>.Ok(new HotelPOS.Contracts.Kitchen.KitchenTicketDto()));

        var (ok, message) = OrderListActions.HandOverAsync(PaidTakeawayStillCooking() with { ReadyTicketCount = 1 }, orders, kitchen).GetAwaiter().GetResult();

        ok.Should().BeTrue(message);
        kitchen.Received(1).HandoverAsync(42, null, Arg.Any<CancellationToken>());
        kitchen.DidNotReceive().HandoverAsync(41, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MyOrders_History_AsksTheServerForMyCompletedOrders_AndShowsNoBillButton()
    {
        var orders = Substitute.For<IOrdersApi>();
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new HotelPOS.Contracts.Auth.CurrentUserDto { Id = 3, Roles = new[] { Roles.Cashier }, Permissions = new[] { Permissions.KitchenHandover, Permissions.BillingOperate } });
        var done = PaidTakeawayStillCooking() with { Status = OrderStatus.Completed, KitchenStatus = KitchenOrderStatus.Completed, OpenTicketCount = 0, FulfillmentState = OrderFulfillmentState.HandedOver, ClosedAtUtc = DateTime.UtcNow, WaiterId = 3 };
        orders.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<OrderSummaryDto>>.Ok(new List<OrderSummaryDto>()));
        orders.ListAsync(Arg.Any<OrderQuery>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<PagedResult<OrderSummaryDto>>.Ok(new PagedResult<OrderSummaryDto> { Items = new[] { done }, Page = 1, PageSize = 50, TotalCount = 1 }));
        var vm = new MyOrdersViewModel(orders, Substitute.For<IRealtimeClient>(), Substitute.For<INavigationService>(), session, Substitute.For<IBillingApi>(), Substitute.For<IKitchenApi>());
        await vm.OnNavigatedToAsync(null);

        vm.SelectedScope = vm.Scopes.Single(s => s.Scope == OrderListScope.History);
        await vm.RefreshAsync();

        await orders.Received().ListAsync(Arg.Is<OrderQuery>(q => q.Scope == OrderListScope.History && q.Mine == true), Arg.Any<CancellationToken>());
        var row = vm.Rows.Should().ContainSingle().Subject;
        (row.CanBill, row.CanHandOver, row.CanViewReceipt).Should().Be((false, false, true));
        row.KitchenDisplay.Label.Should().Be("Handed over");
        vm.SummaryText.Should().Be("1 completed order");
    }

    // Live walk 2026-12-09: clearing the chip lists made the ListBox push a null selection, which in History started another reload,
    // whose rebuild cleared the chips again (an endless reload). The test plays the ListBox's part.
    [Fact]
    public async Task Orders_History_LoadsOnce_EvenWhenTheChipListsPushANullSelectionWhileRebuilt()
    {
        var orders = Substitute.For<IOrdersApi>();
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new HotelPOS.Contracts.Auth.CurrentUserDto { Id = 1, Roles = new[] { Roles.Admin }, Permissions = new[] { Permissions.BillingOperate } });
        orders.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<OrderSummaryDto>>.Ok(new List<OrderSummaryDto>()));
        var done = PaidTakeawayStillCooking() with { Status = OrderStatus.Completed, OpenTicketCount = 0, KitchenStatus = KitchenOrderStatus.Completed, ClosedAtUtc = DateTime.UtcNow };
        orders.ListAsync(Arg.Any<OrderQuery>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<PagedResult<OrderSummaryDto>>.Ok(new PagedResult<OrderSummaryDto> { Items = new[] { done }, Page = 1, PageSize = 50, TotalCount = 1 }));
        var vm = new ActiveOrdersViewModel(orders, Substitute.For<IRealtimeClient>(), Substitute.For<INavigationService>(), session, Substitute.For<IBillingApi>());
        vm.ChannelFilters.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                vm.SelectedChannelFilter = null;
            }
        };
        await vm.OnNavigatedToAsync(null);

        vm.SelectedScope = vm.Scopes.Single(s => s.Scope == OrderListScope.History);
        await Task.Delay(300);

        await orders.Received(1).ListAsync(Arg.Any<OrderQuery>(), Arg.Any<CancellationToken>());
        vm.Rows.Should().ContainSingle().Which.CanViewReceipt.Should().BeTrue();
        vm.SummaryText.Should().Be("1 completed order");
    }

    [Fact]
    public async Task MyOrders_Active_KeepsAPaidOrderThatIsStillCooking_WithHandoverButNoBill()
    {
        var orders = Substitute.For<IOrdersApi>();
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new HotelPOS.Contracts.Auth.CurrentUserDto { Id = 3, Roles = new[] { Roles.Cashier }, Permissions = new[] { Permissions.KitchenHandover, Permissions.BillingOperate } });
        var ready = PaidTakeawayStillCooking() with { WaiterId = 3, KitchenStatus = KitchenOrderStatus.Ready, ReadyTicketCount = 1, FulfillmentState = OrderFulfillmentState.AwaitingCollection };
        orders.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<OrderSummaryDto>>.Ok(new List<OrderSummaryDto> { ready }));
        var vm = new MyOrdersViewModel(orders, Substitute.For<IRealtimeClient>(), Substitute.For<INavigationService>(), session, Substitute.For<IBillingApi>(), Substitute.For<IKitchenApi>());

        await vm.OnNavigatedToAsync(null);

        var row = vm.Rows.Should().ContainSingle().Subject;
        (row.CanBill, row.CanHandOver, row.IsReady).Should().Be((false, true, true));
        row.FulfillmentDisplay.Label.Should().Be("Awaiting collection");
    }
}
