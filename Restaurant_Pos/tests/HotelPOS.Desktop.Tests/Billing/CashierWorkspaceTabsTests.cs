using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Cash;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Billing;

// Phase 19 wave B: the Phase 9/14 destinations of the cashier workspace - Refunds tab, Shift tab, Active / Held / Hand over rows, Quick bill and the
// kitchen-event strip. The queue itself is covered by CashierWorkspaceViewModelTests.
public sealed class CashierWorkspaceTabsTests
{
    private readonly IBillingApi _api = Substitute.For<IBillingApi>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();
    private readonly FakeRealtimeClient _realtime = new();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();
    private readonly ICashierWorkspaceApi _extras = Substitute.For<ICashierWorkspaceApi>();
    private readonly IKitchenApi _kitchen = Substitute.For<IKitchenApi>();
    private ShiftBarViewModel? _shiftBar;

    public CashierWorkspaceTabsTests()
    {
        _api.GetPendingAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<BillSummaryDto>>.Ok(new List<BillSummaryDto>()));
        _api.GetClosedAsync(Arg.Any<DateOnly?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(ApiResult<List<BillSummaryDto>>.Ok(new List<BillSummaryDto>
        {
            Closed(7, "T02", 1134m, refunded: 0m),
            Closed(8, "T09", 820m, refunded: 120m),
            Closed(9, "T11", 400m, refunded: 400m),
        }));
        _api.GetPaymentMethodsAsync(false, Arg.Any<CancellationToken>()).Returns(ApiResult<List<PaymentMethodDto>>.Ok(new List<PaymentMethodDto>()));
        _extras.GetAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<CashierWorkspaceDto>.Ok(new CashierWorkspaceDto
        {
            ServerTimeUtc = DateTime.UtcNow,
            ActiveOrders = new[]
            {
                Order(21, OrderType.DineIn, tableId: 5, "T05", OrderStatus.Submitted),
                Order(22, OrderType.Takeaway, tableId: null, string.Empty, OrderStatus.Served, customer: "Asha"),
            },
            HeldOrders = new[] { Order(23, OrderType.Takeaway, tableId: null, string.Empty, OrderStatus.Draft) },
            CounterTickets = new[]
            {
                new CounterTicketDto { TicketId = 71, TicketNumber = "K-71", OrderId = 22, OrderNumber = 22, OrderType = OrderType.Takeaway, CustomerName = "Asha", IsPaid = false, ItemCount = 2, ItemSummary = "2 x Biryani" },
            },
        }));
    }

    [Fact]
    public async Task RefundsTab_ListsTodaysSettledBillsThatHaveARefund_NewestFirstWithACount()
    {
        var workspace = Create();
        await workspace.OnNavigatedToAsync(null);

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Refunds);

        workspace.IsClosedFilter.Should().BeTrue();
        workspace.Bills.Select(b => b.Id).Should().BeEquivalentTo(new[] { 8, 9 }, "bill 7 has no refund on it");
        workspace.Chips.Single(c => c.Filter == QueueFilter.Refunds).Count.Should().Be(2);
        workspace.EmptyTitle.Should().Be("No refunds today");
        workspace.Dispose();
    }

    [Fact]
    public async Task RefundsTab_WithNoRefunds_SaysSo()
    {
        _api.GetClosedAsync(Arg.Any<DateOnly?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<List<BillSummaryDto>>.Ok(new List<BillSummaryDto> { Closed(7, "T02", 1134m, refunded: 0m) }));
        var workspace = Create();
        await workspace.OnNavigatedToAsync(null);

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Refunds);

        workspace.Bills.Should().BeEmpty();
        workspace.IsEmpty.Should().BeTrue();
        workspace.Chips.Single(c => c.Filter == QueueFilter.Refunds).Count.Should().Be(0);
        workspace.Dispose();
    }

    [Fact]
    public async Task ShiftTab_WithoutAShift_OffersOnlyOpenShift_AndFollowsTheShiftWhenItOpens()
    {
        var workspace = Create();
        await workspace.OnNavigatedToAsync(null);

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Shift);

        workspace.IsRowFilter.Should().BeTrue();
        workspace.Rows.Should().ContainSingle();
        workspace.Rows[0].Title.Should().Be("No shift open");
        workspace.Rows[0].ShiftAction.Should().Be("open");
        workspace.Rows[0].ActionLabel.Should().Be("Open shift");

        // Opened from the top bar while this tab is showing: the rows follow without a click.
        _shiftBar!.Shift = new CashShiftDto { Id = 5, CashierName = "Cashier One", OpenedAtUtc = DateTime.UtcNow.AddHours(-1), ExpectedCash = 1500m };

        workspace.Rows.Select(r => r.ShiftAction).Should().Equal("xreport", "movement", "handover", "close");
        workspace.Rows[0].Title.Should().StartWith("Shift open");
        workspace.Rows[0].Detail.Should().Be($"expected {Money.Format(1500m)}");
        workspace.Rows.Should().OnlyContain(r => r.Kind == WorkspaceRowKind.Shift && r.CanAct);
        workspace.Dispose();
    }

    [Fact]
    public async Task ShiftTab_IsOnlyOnTheChipList_ForACashierWhoMayOperateAShift()
    {
        var workspace = Create();
        workspace.Chips.Select(c => c.Filter).Should().Contain(QueueFilter.Shift);
        workspace.Dispose();

        var waiter = Create(role: "Waiter");
        waiter.Chips.Select(c => c.Filter).Should().NotContain(QueueFilter.Shift, "a waiter has no shift.operate");
        waiter.Dispose();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ActiveHeldAndHandOver_CountOnTheirChips_AndListTheirRows()
    {
        var workspace = Create();
        await workspace.OnNavigatedToAsync(null);

        workspace.Chips.Single(c => c.Filter == QueueFilter.Active).Count.Should().Be(2);
        workspace.Chips.Single(c => c.Filter == QueueFilter.Held).Count.Should().Be(1);
        workspace.Chips.Single(c => c.Filter == QueueFilter.Pickups).Count.Should().Be(1);

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Active);
        workspace.Rows.Select(r => r.Kind).Should().OnlyContain(k => k == WorkspaceRowKind.ActiveOrder);
        workspace.Rows.Select(r => r.ActionLabel).Should().Equal("Open", "Bill");

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Held);
        workspace.Rows.Should().ContainSingle().Which.ActionLabel.Should().Be("Resume");
        workspace.Rows[0].Badge.Should().Be("Held");

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Pickups);
        var pickup = workspace.Rows.Should().ContainSingle().Subject;
        pickup.Badge.Should().Be("Payment pending");
        pickup.ActionLabel.Should().Be("Hand over");
        workspace.Dispose();
    }

    [Fact]
    public async Task AHeldRow_ResumesInTheOrderBuilder_AndADineInRowOpensItsTable()
    {
        var workspace = Create();
        await workspace.OnNavigatedToAsync(null);

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Held);
        await workspace.RunRowActionCommand.ExecuteAsync(workspace.Rows[0]);
        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(
            Arg.Is<object?>(p => p is OrderBuilderContext && ((OrderBuilderContext)p).Mode == OrderBuilderMode.EditDraft && ((OrderBuilderContext)p).OrderId == 23));

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Active);
        await workspace.RunRowActionCommand.ExecuteAsync(workspace.Rows[0]);
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Tables, 5);
        workspace.Dispose();
    }

    [Fact]
    public async Task HandOver_AsksWhoCollected_CallsTheKitchenAndRefreshes()
    {
        _dialogs.PromptAsync("Hand over", Arg.Is<string>(m => m.Contains("K-71") && m.Contains("not paid yet")), "Hand over", Arg.Any<bool>(), Arg.Any<string>()).Returns(" Ravi ");
        _kitchen.HandoverAsync(71, "Ravi", Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketDto>.Ok(new KitchenTicketDto()));
        var workspace = Create();
        await workspace.OnNavigatedToAsync(null);
        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Pickups);
        _extras.ClearReceivedCalls();

        await workspace.RunRowActionCommand.ExecuteAsync(workspace.Rows[0]);

        await _kitchen.Received(1).HandoverAsync(71, "Ravi", Arg.Any<CancellationToken>());
        _notifications.Received(1).Success("K-71 handed over.");
        await _extras.Received().GetAsync(Arg.Any<CancellationToken>());
        workspace.Dispose();
    }

    [Fact]
    public async Task HandOver_WhenTheDialogIsCancelled_DoesNothing()
    {
        _dialogs.PromptAsync("Hand over", Arg.Any<string>(), "Hand over", Arg.Any<bool>(), Arg.Any<string>()).Returns((string?)null);
        var workspace = Create();
        await workspace.OnNavigatedToAsync(null);
        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Pickups);

        await workspace.RunRowActionCommand.ExecuteAsync(workspace.Rows[0]);

        await _kitchen.DidNotReceiveWithAnyArgs().HandoverAsync(default, default);
        workspace.Dispose();
    }

    [Fact]
    public async Task ARoleWithoutKitchenHandover_SeesTheHandOverRowButCannotAct()
    {
        var workspace = Create(role: "Waiter");
        await workspace.OnNavigatedToAsync(null);
        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Pickups);

        workspace.Rows.Should().ContainSingle().Which.CanAct.Should().BeFalse();
        workspace.Dispose();
    }

    [Fact]
    public async Task ANotificationForReadyCounterFood_OpensTheWorkspaceOnItsHandOverList()
    {
        var workspace = Create();

        await workspace.OnNavigatedToAsync(QueueFilter.Pickups);

        workspace.Filter.Should().Be(QueueFilter.Pickups);
        workspace.Rows.Should().ContainSingle().Which.Kind.Should().Be(WorkspaceRowKind.Pickup);
        workspace.Dispose();
    }

    [Fact]
    public async Task KitchenEvents_AppearAtTheTopOfTheHandOverList_NewestFirst_AndNeverMoreThanSix()
    {
        var workspace = Create();
        await workspace.OnNavigatedToAsync(QueueFilter.Pickups);

        for (var i = 1; i <= 8; i++)
        {
            _realtime.Publish(HubEvents.KitchenTicketUncollected, new KitchenTicketUncollectedEvent { TicketId = i, TicketNumber = $"K-{i}", TableCode = "T05", WaitingMinutes = 4 });
        }

        await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Pickups);
        var events = workspace.Rows.Where(r => r.Kind == WorkspaceRowKind.KitchenEvent).ToList();
        events.Should().HaveCount(6);
        events[0].Title.Should().Contain("K-8").And.Contain("uncollected");
        events[0].Badge.Should().Be("Uncollected");
        events[0].CanAct.Should().BeFalse();
        workspace.Rows.Last().Kind.Should().Be(WorkspaceRowKind.Pickup, "the real tickets follow the strip");
        workspace.Dispose();
    }

    [Fact]
    public async Task QuickBill_OpensTheOrderBuilderOnACounterSale()
    {
        var workspace = Create();

        await workspace.QuickBillCommand.ExecuteAsync(null);

        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<object?>(p =>
            p is OrderBuilderContext && ((OrderBuilderContext)p).QuickBill && ((OrderBuilderContext)p).OrderType == OrderType.Takeaway && ((OrderBuilderContext)p).TableId == null));
        workspace.Dispose();
    }

    private CashierWorkspaceViewModel Create(string role = "Cashier")
    {
        var session = new AuthSession(new InMemorySecureStore());
        session.Start(TestData.Login("user1", roles: role));
        var settings = new InMemorySettings(new ClientSettings { ApiBaseUrl = "http://server:5000", DeviceName = "BILLING-01", DeviceType = DeviceType.Billing });
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var printing = new ShiftReportPrinting(Substitute.For<IPrinterProfiles>(), Substitute.For<IDocumentPrinter>(), _navigation, _notifications);
        _shiftBar = new ShiftBarViewModel(Substitute.For<ICashApi>(), _api, _realtime, session, settings, _dialogs, _notifications, printing);

        var services = new ServiceCollection();
        services.AddSingleton(_api);
        services.AddSingleton(system);
        services.AddSingleton<IRealtimeClient>(_realtime);
        services.AddSingleton(_navigation);
        services.AddSingleton(_dialogs);
        services.AddSingleton(_notifications);
        services.AddSingleton<IAuthSession>(session);
        services.AddSingleton(Substitute.For<IDocumentPrinter>());
        services.AddSingleton<IClientSettingsService>(settings);
        services.AddSingleton(_extras);
        services.AddSingleton(_kitchen);
        services.AddSingleton(_shiftBar);
        return new CashierWorkspaceViewModel(_api, _realtime, settings, _notifications, _navigation, services.BuildServiceProvider());
    }

    private static OrderSummaryDto Order(int id, OrderType type, int? tableId, string table, OrderStatus status, string? customer = null) => new()
    {
        Id = id, OrderNumber = id, OrderType = type, TableId = tableId, TableCode = table, CustomerName = customer, WaiterName = "Arun",
        Status = status, ItemCount = 2, ApproxTotal = 340m, GuestCount = 2, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-12),
    };

    private static BillSummaryDto Closed(int id, string table, decimal total, decimal refunded) => new()
    {
        Id = id, BillNumber = id, OrderNumber = 1000 + id, TableCode = table, WaiterName = "Arun", Status = BillStatus.Settled, PaymentStatus = PaymentStatus.Paid,
        GrandTotal = total, PaidAmount = total, RefundedAmount = refunded, RequestedAtUtc = DateTime.UtcNow.AddMinutes(-90), SettledAtUtc = DateTime.UtcNow.AddMinutes(-30 - id),
    };
}
