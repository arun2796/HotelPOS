using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reports;
using HotelPOS.Desktop.Modules.Dashboard;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 19 wave B: the waiter home (Dashboard for a waiter) - groups, the kitchen list, Ready tickets with Confirm pickup, held orders to resume,
// the pickup history and the drafts kept on this terminal with their Retry / Check status / Discard.
public sealed class WaiterHomeTests : IDisposable
{
    private const int WaiterId = 7;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hotelpos-waiterhome-" + Guid.NewGuid().ToString("N"));
    private readonly IReportsApi _reports = Substitute.For<IReportsApi>();
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly IFloorApi _floor = Substitute.For<IFloorApi>();
    private readonly IKitchenApi _kitchen = Substitute.For<IKitchenApi>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();
    private readonly LocalDraftStore _drafts;
    private static readonly DateTime Now = DateTime.UtcNow;

    public WaiterHomeTests()
    {
        _drafts = new LocalDraftStore(new HotelPOS.Desktop.Services.Configuration.AppPaths("test", _root, _root), NullLogger<LocalDraftStore>.Instance);
        _reports.GetMyDayAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<WaiterDashboardDto>.Ok(new WaiterDashboardDto { BusinessDay = new DateOnly(2026, 12, 2), OrdersToday = 5, SalesToday = 900m, GeneratedAtUtc = Now }));
        _floor.GetWaiterHomeAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<WaiterHomeDto>.Ok(new WaiterHomeDto
        {
            Groups = new[]
            {
                Order(1, 5, "T05", OrderStatus.Preparing),
                Order(2, 6, "T06", OrderStatus.BillRequested),
            },
            PendingTickets = new[] { Ticket(11, "K-11", 5, "T05", KitchenOrderStatus.Preparing, Now.AddMinutes(-7)) },
            ReadyTickets = new[] { Ticket(12, "K-12", 6, "T06", KitchenOrderStatus.Ready, Now.AddMinutes(-9), readyAt: Now.AddMinutes(-2)) },
            HeldOrders = new[] { Order(3, 8, "T08", OrderStatus.Draft) },
            AvailableTables = new[] { new WaiterAvailableTableDto { Id = 9, Code = "T09", SectionName = "Ground", Capacity = 4 } },
            AvailableTableCount = 1,
        }));
        _kitchen.GetCompletedAsync(null, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketListDto>.Ok(new KitchenTicketListDto
        {
            Tickets = new[]
            {
                Picked(21, "K-21", "Arun", PickupKind.WaiterPickup, Now.AddMinutes(-30)),
                Picked(22, "K-22", "Priya", PickupKind.WaiterPickup, Now.AddMinutes(-20)),
                Picked(23, "K-23", "Arun", PickupKind.ManagerOverride, Now.AddMinutes(-10)),
            },
        }));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task TheHome_ListsGroupsKitchenReadyHeldAndFreeTables_AndSummarisesThem()
    {
        var vm = await OpenAsync();

        vm.IsWaiterView.Should().BeTrue();
        vm.MyGroups.Select(g => g.TableCode).Should().Equal("T05", "T06");
        vm.MyGroups[1].IsPaymentPending.Should().BeTrue();
        vm.MyGroups[0].CanContinue.Should().BeTrue("items can be added until the bill is asked for");
        vm.MyGroups[1].CanContinue.Should().BeFalse();
        vm.PendingTickets.Should().ContainSingle().Which.StatusText.Should().StartWith("Cooking · 7 min");
        vm.ReadyTickets.Should().ContainSingle().Which.Label.Should().Be("T06 · K-12");
        vm.HeldGroups.Should().ContainSingle().Which.TableCode.Should().Be("T08");
        vm.HasHeldGroups.Should().BeTrue();
        vm.AvailableTables.Should().ContainSingle().Which.CapacityText.Should().Be("4 seats");
        vm.WaiterHomeSummary.Should().Be("2 groups · 1 in kitchen · 1 ready · 0 payment pending · 1 held · 1 free tables");
    }

    [Fact]
    public async Task ResumeHeld_OpensTheDraftInTheBuilder_ForItsTable()
    {
        var vm = await OpenAsync();

        await vm.ResumeHeldCommand.ExecuteAsync(vm.HeldGroups[0]);

        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<object?>(p =>
            p is OrderBuilderContext && ((OrderBuilderContext)p).Mode == OrderBuilderMode.EditDraft && ((OrderBuilderContext)p).OrderId == 3 && ((OrderBuilderContext)p).TableId == 8));
    }

    [Fact]
    public async Task ContinueAGroup_AddsToItsOrder_ButAGroupAwaitingPaymentOpensItsTable()
    {
        var vm = await OpenAsync();

        await vm.ContinueGroupCommand.ExecuteAsync(vm.MyGroups[0]);
        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<object?>(p =>
            p is OrderBuilderContext && ((OrderBuilderContext)p).Mode == OrderBuilderMode.AppendItems && ((OrderBuilderContext)p).OrderId == 1));

        await vm.ContinueGroupCommand.ExecuteAsync(vm.MyGroups[1]);
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Tables, 6);
    }

    [Fact]
    public async Task ConfirmPickup_ActsOnExactlyThatTicket_AndRefreshes()
    {
        _orders.ConfirmTicketPickupAsync(12, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketDto>.Ok(new KitchenTicketDto()));
        var vm = await OpenAsync();
        _floor.ClearReceivedCalls();

        await vm.ConfirmTicketPickupCommand.ExecuteAsync(vm.ReadyTickets[0]);

        await _orders.Received(1).ConfirmTicketPickupAsync(12, Arg.Any<CancellationToken>());
        vm.ErrorMessage.Should().BeNull();
        await _floor.Received().GetWaiterHomeAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmPickup_WhenTheServerRefuses_ShowsWhy()
    {
        _orders.ConfirmTicketPickupAsync(12, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketDto>.Fail(ErrorCodes.BusinessRule, "That ticket is not ready."));
        var vm = await OpenAsync();

        await vm.ConfirmTicketPickupCommand.ExecuteAsync(vm.ReadyTickets[0]);

        vm.ErrorMessage.Should().Contain("not ready");
    }

    [Fact]
    public async Task PickupHistory_ShowsOnlyThisWaitersTickets_NewestFirst_WithHowTheyLeft()
    {
        var vm = await OpenAsync();
        await Task.Delay(50);

        vm.PickedTickets.Select(p => p.Label).Should().Equal("T05 · K-23", "T05 · K-21");
        vm.PickedTickets[0].PickedText.Should().EndWith("Manager confirmed");
        vm.PickedTickets[1].PickedText.Should().EndWith("Waiter picked up");
        vm.HasPickedTickets.Should().BeTrue();
    }

    [Fact]
    public async Task PickupHistory_IsOptional_ARoleThatMayNotReadItJustGetsNoSection()
    {
        _kitchen.GetCompletedAsync(null, Arg.Any<CancellationToken>()).Returns(ApiResult<KitchenTicketListDto>.Fail(ErrorCodes.Forbidden, "no"));
        var vm = await OpenAsync();
        await Task.Delay(50);

        vm.PickedTickets.Should().BeEmpty();
        vm.HasPickedTickets.Should().BeFalse();
        vm.MyGroups.Should().HaveCount(2, "the rest of the home still loads");
    }

    [Fact]
    public async Task TheDrafts_OfThisTerminal_ShowOnTheHome_WithRetryCheckStatusAndGuardedDiscard()
    {
        var key = Guid.NewGuid();
        _drafts.Save(new LocalDraft
        {
            Key = DraftKey.DineInNew(WaiterId, 5), TableId = 5, TableCode = "T05", Mode = OrderBuilderMode.NewOrder, GuestCount = 2,
            PendingKey = key, PendingRequest = "{}", PendingKind = PendingSendKind.Send,
            Lines = new[] { new DraftLine { MenuItemId = 20, Name = "Butter Naan", UnitPrice = 50m, Quantity = 1 } },
        });
        _drafts.Save(new LocalDraft
        {
            Key = DraftKey.DineInNew(WaiterId, 6), TableId = 6, TableCode = "T06", Mode = OrderBuilderMode.NewOrder, GuestCount = 2,
            Lines = new[] { new DraftLine { MenuItemId = 20, Name = "Butter Naan", UnitPrice = 50m, Quantity = 1 } },
        });
        var vm = await OpenAsync();

        vm.Drafts.Should().NotBeNull();
        vm.Drafts!.HasDrafts.Should().BeTrue();
        vm.Drafts.Rows.Should().HaveCount(2);
        var waiting = vm.Drafts.Rows.Single(r => r.Title.Contains("T05"));
        var unsent = vm.Drafts.Rows.Single(r => r.Title.Contains("T06"));
        (waiting.CanRetry, waiting.CanDiscard).Should().Be((true, false), "a send that may be in the kitchen is retried or checked, never thrown away");
        (unsent.CanRetry, unsent.CanDiscard).Should().Be((false, true));

        // Discard of the waiting one is refused with an explanation; the unsent one goes.
        await vm.Drafts.DiscardCommand.ExecuteAsync(waiting);
        vm.Drafts.StatusMessage.Should().Contain("waiting for confirmation");
        vm.Drafts.Rows.Should().HaveCount(2);
        await vm.Drafts.DiscardCommand.ExecuteAsync(unsent);
        vm.Drafts.Rows.Should().ContainSingle();

        // Check status: the server never saw the key, so the draft is unsent again and can then be discarded.
        _orders.GetByKeyAsync(key, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.NotFound, "No order"));
        await vm.Drafts.CheckStatusCommand.ExecuteAsync(vm.Drafts.Rows[0]);
        vm.Drafts.Rows[0].CanDiscard.Should().BeTrue();
    }

    private async Task<DashboardViewModel> OpenAsync()
    {
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(TestData.Login("waiter1", roles: "Waiter").User with { Id = WaiterId, DisplayName = "Arun" });
        var vm = new DashboardViewModel(_reports, new FakeRealtimeClient(), session, _navigation, Substitute.For<IDevicesApi>(), _orders, _floor,
            Substitute.For<IAuditApi>(), new NoticeCenter(new ImmediateDispatcher()), Substitute.For<IMenuCache>(), _drafts, _kitchen);
        await vm.OnNavigatedToAsync(null);
        return vm;
    }

    private static OrderSummaryDto Order(int id, int tableId, string table, OrderStatus status) => new()
    {
        Id = id, OrderNumber = 1000 + id, TableId = tableId, TableCode = table, WaiterName = "Arun", GuestCount = 2, Status = status, ItemCount = 2, ApproxTotal = 300m,
        CreatedAtUtc = Now.AddMinutes(-15), SubmittedAtUtc = Now.AddMinutes(-14),
    };

    private static WaiterTicketDto Ticket(int id, string number, int tableId, string table, KitchenOrderStatus status, DateTime created, DateTime? readyAt = null) => new()
    {
        Id = id, TicketNumber = number, OrderId = 1, OrderNumber = 1001, TableId = tableId, TableCode = table, Status = status, CreatedAtUtc = created, ReadyAtUtc = readyAt,
        ItemCount = 2, ItemSummary = "2 x Dosa",
    };

    private static KitchenTicketDto Picked(int id, string number, string waiter, PickupKind kind, DateTime at) => new()
    {
        Id = id, TicketNumber = number, TableCode = "T05", WaiterName = waiter, Status = KitchenOrderStatus.Completed, CompletedAtUtc = at, PickupKind = kind,
        Items = new[] { new KitchenTicketItemDto { Name = "Dosa", Quantity = 2 } },
    };
}
