using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Admin;
using HotelPOS.Desktop.Modules.Dashboard;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Owner UAT 2026-12-08, defect UAT-05: a takeaway or delivery sent to the kitchen could not be reopened on Windows. Dashboard View went to
// Tables with a null table id; Orders and My Orders "View" requested the bill at once (so looking at an order sent it to billing), and nothing
// offered Add items. Every active order is now reached by its OrderId and continued in its own channel.
public sealed class OrderContinuationTests
{
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly IBillingApi _billing = Substitute.For<IBillingApi>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();

    private static OrderSummaryDto Summary(int id, OrderType type, OrderStatus status = OrderStatus.Preparing, int? tableId = null) => new()
    {
        Id = id, OrderNumber = 1000 + id, OrderType = type, Status = status, TableId = tableId,
        TableCode = type == OrderType.DineIn ? "T05" : type == OrderType.Takeaway ? $"TA-{1000 + id}" : $"DL-{1000 + id}",
        GuestCount = 1, WaiterId = 7, WaiterName = "Arun", ItemCount = 2, ApproxTotal = 300m, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-10),
    };

    private static OrderDetailDto DetailOf(OrderSummaryDto s) => new()
    {
        Id = s.Id, OrderNumber = s.OrderNumber, OrderType = s.OrderType, Status = s.Status, TableId = s.TableId, TableCode = s.TableCode, GuestCount = 1,
        WaiterId = 7, WaiterName = "Arun", RowVersion = "RV",
        CustomerName = s.OrderType == OrderType.Delivery ? "Priya" : null, CustomerPhone = s.OrderType == OrderType.Delivery ? "9876543210" : null,
        DeliveryAddress = s.OrderType == OrderType.Delivery ? "12 Gandhi Road" : null,
        Tickets = new[] { new OrderTicketDto { Id = 1, TicketNumber = $"{s.OrderNumber}-1-MAIN", StationCode = "MAIN", Status = KitchenOrderStatus.Preparing, BatchNumber = 1 } },
    };

    private static IAuthSession Session(string roles)
    {
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(TestData.Login("user1", roles: roles).User);
        return session;
    }

    private void ServerHas(params OrderSummaryDto[] orders)
    {
        _orders.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<OrderSummaryDto>>.Ok(orders.ToList()));
        foreach (var o in orders)
        {
            _orders.GetAsync(o.Id, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(DetailOf(o)));
        }
    }

    private async Task<ActiveOrdersViewModel> OrdersScreenAsync(string roles = "Manager", object? parameter = null)
    {
        var vm = new ActiveOrdersViewModel(_orders, new FakeRealtimeClient(), _navigation, Session(roles), _billing);
        await vm.OnNavigatedToAsync(parameter);
        return vm;
    }

    [Fact]
    public async Task UAT05_OrdersScreen_ViewOfATakeaway_ShowsTheOrder_AndNeverRequestsTheBill()
    {
        var takeaway = Summary(1, OrderType.Takeaway);
        ServerHas(takeaway);
        var vm = await OrdersScreenAsync();

        await vm.OpenCommand.ExecuteAsync(vm.Rows.Single());
        await Task.Delay(50);

        vm.SelectedRow!.Order.Id.Should().Be(1);
        await _orders.DidNotReceive().RequestBillAsync(Arg.Any<int>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>());
        vm.CanContinueSelection.Should().BeTrue();
        vm.CanBillSelection.Should().BeTrue("the manager takes payment; only on that button");
        vm.CanOpenSelection.Should().BeFalse("a takeaway has no table to open");
        vm.DetailTickets.Should().Equal("1001-1-MAIN · Preparing");
    }

    [Fact]
    public async Task UAT05_ContinueOrder_OpensTheBuilderOnTheSameTakeaway_InItsChannel()
    {
        ServerHas(Summary(1, OrderType.Takeaway));
        var vm = await OrdersScreenAsync();
        vm.SelectedRow = vm.Rows.Single();

        await vm.ContinueSelectedCommand.ExecuteAsync(null);

        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<OrderBuilderContext>(c =>
            c.OrderId == 1 && c.OrderNumber == 1001 && c.Mode == OrderBuilderMode.AppendItems && c.OrderType == OrderType.Takeaway && c.TableId == null && c.TableCode == "Takeaway"));
    }

    [Fact]
    public async Task UAT05_Delivery_ShowsItsCustomer_AndBillOnlyWhenAsked()
    {
        var delivery = Summary(2, OrderType.Delivery, OrderStatus.Served);
        ServerHas(delivery);
        _orders.RequestBillAsync(2, Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>()).Returns(ApiResult<HotelPOS.Contracts.Billing.BillDetailDto>.Ok(new HotelPOS.Contracts.Billing.BillDetailDto { Id = 55 }));
        var vm = await OrdersScreenAsync();
        vm.SelectedRow = vm.Rows.Single();
        await Task.Delay(50);

        vm.DetailCustomerText.Should().Be("Priya · 9876543210 · 12 Gandhi Road");
        await _orders.DidNotReceive().RequestBillAsync(Arg.Any<int>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>());

        await vm.BillSelectedCommand.ExecuteAsync(null);
        await _orders.Received(1).RequestBillAsync(2, Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>());
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Billing, 55);
    }

    [Fact]
    public async Task UAT05_OrdersScreen_OpenedOnAnOrderId_SelectsThatOrder()
    {
        ServerHas(Summary(1, OrderType.DineIn, tableId: 5), Summary(2, OrderType.Delivery), Summary(3, OrderType.Takeaway));

        var vm = await OrdersScreenAsync(parameter: new OrderFocus(2));

        vm.SelectedRow!.Order.Id.Should().Be(2);
    }

    [Fact]
    public async Task UAT05_DashboardView_ReachesEachChannelByOrderId()
    {
        var dineIn = Summary(1, OrderType.DineIn, tableId: 5);
        var takeaway = Summary(2, OrderType.Takeaway);
        var delivery = Summary(3, OrderType.Delivery);
        var vm = Dashboard(Session("Manager"));

        await vm.ViewOrderCommand.ExecuteAsync(new OrderRow(dineIn, "1 min", "₹300.00"));
        await vm.ViewOrderCommand.ExecuteAsync(new OrderRow(takeaway, "1 min", "₹300.00"));
        await vm.ViewOrderCommand.ExecuteAsync(new OrderRow(delivery, "1 min", "₹300.00"));

        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Tables, 5);
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Orders, new OrderFocus(2));
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Orders, new OrderFocus(3));
        await _navigation.DidNotReceive().NavigateToAsync(ModuleRegistry.Tables, null);
    }

    [Fact]
    public async Task UAT05_DashboardView_ForStaffWithoutTheOrdersScreen_OpensTheOrderInTheBuilder()
    {
        var vm = Dashboard(Session("Waiter"));

        await vm.ViewOrderCommand.ExecuteAsync(new OrderRow(Summary(3, OrderType.Delivery), "1 min", "₹300.00"));

        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<OrderBuilderContext>(c =>
            c.OrderId == 3 && c.Mode == OrderBuilderMode.AppendItems && c.OrderType == OrderType.Delivery));
    }

    [Fact]
    public async Task UAT05_MyOrders_ViewOfADelivery_ContinuesIt_AndBillIsAButtonOfItsOwn()
    {
        var delivery = Summary(3, OrderType.Delivery);
        ServerHas(delivery);
        var vm = new MyOrdersViewModel(_orders, new FakeRealtimeClient(), _navigation, Session("Cashier"), _billing);
        await vm.OnNavigatedToAsync(null);
        var row = vm.Rows.Should().ContainSingle().Subject;

        await vm.OpenCommand.ExecuteAsync(row);

        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<OrderBuilderContext>(c => c.OrderId == 3 && c.OrderType == OrderType.Delivery));
        await _orders.DidNotReceive().RequestBillAsync(Arg.Any<int>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>(), Arg.Any<bool>());
        row.CanBill.Should().BeTrue();
        row.TotalText.Should().StartWith("₹");
    }

    [Fact]
    public void UAT05_ContinueContext_KeepsHeldOrdersHeld_AndPaidOrdersGoSupplemental()
    {
        OrderNavigation.ContinueContext(Summary(1, OrderType.Takeaway, OrderStatus.Draft)).Mode.Should().Be(OrderBuilderMode.EditDraft);
        OrderNavigation.ContinueContext(Summary(1, OrderType.Takeaway, OrderStatus.Paid)).Mode.Should().Be(OrderBuilderMode.AppendItems,
            "the builder sends items for a paid order as a supplemental order; the invoice is never changed");
        OrderNavigation.CanContinue(OrderStatus.Billed).Should().BeFalse("a finalized invoice is reopened by a manager first");
        OrderNavigation.CanContinue(OrderStatus.Cancelled).Should().BeFalse();
    }

    private DashboardViewModel Dashboard(IAuthSession session)
    {
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto()));
        var audit = Substitute.For<IAuditApi>();
        audit.QueryAsync(Arg.Any<AuditLogQuery>(), Arg.Any<CancellationToken>()).Returns(ApiResult<PagedResult<AuditLogDto>>.Ok(new PagedResult<AuditLogDto>()));
        return new DashboardViewModel(Substitute.For<IReportsApi>(), new FakeRealtimeClient(), session, _navigation, Substitute.For<IDevicesApi>(), _orders, floor, audit,
            new NoticeCenter(new ImmediateDispatcher()), Substitute.For<IMenuCache>());
    }
}
