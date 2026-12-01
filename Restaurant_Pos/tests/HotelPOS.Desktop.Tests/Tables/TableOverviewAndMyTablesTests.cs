using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Dashboard;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Tables;

public sealed class TableOverviewAndMyTablesTests
{
    [Fact]
    public async Task Dashboard_WaiterMyTables_SyncsCountersWithMyTablesAndNavigatesToMyTablesMode()
    {
        var reports = Substitute.For<IReportsApi>();
        reports.GetMyDayAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<WaiterDashboardDto>.Ok(new WaiterDashboardDto
        {
            BusinessDay = new DateOnly(2026, 11, 30),
            OrdersToday = 4,
            OpenOrders = 1, // stale fallback figure intentionally different from live 2 below
            SalesToday = 1200m,
            TablesServing = 1,
            CoversToday = 7,
            GeneratedAtUtc = DateTime.UtcNow,
        }));

        var floor = Substitute.For<IFloorApi>();
        floor.GetMyTablesAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<WaiterTablesOverviewDto>.Ok(new WaiterTablesOverviewDto
        {
            TableCount = 2,
            TotalGuestCount = 6,
            ActiveOrderCount = 3,
            ReadyItemCount = 2,
            BillRequestedCount = 1,
            TotalOrderAmount = 950m,
            ServerTimeUtc = DateTime.UtcNow,
            Tables = new[]
            {
                new MyTableDto
                {
                    TableId = 1, TableCode = "T01", SectionName = "Main", GuestCount = 4,
                    ActiveOrderCount = 2, PrimaryOrderId = 10, PrimaryOrderNumber = 1010,
                    PrimaryOrderStatus = OrderStatus.Ready, ReadyItemCount = 2,
                    BillRequestStatus = "None", HasBillRequested = false,
                    LastActivityUtc = DateTime.UtcNow.AddMinutes(-3), OrderAmount = 600m,
                },
                new MyTableDto
                {
                    TableId = 4, TableCode = "T04", SectionName = "Patio", GuestCount = 2,
                    ActiveOrderCount = 1, PrimaryOrderId = 11, PrimaryOrderNumber = 1011,
                    PrimaryOrderStatus = OrderStatus.BillRequested, ReadyItemCount = 0,
                    BillRequestStatus = "Bill requested", HasBillRequested = true,
                    LastActivityUtc = DateTime.UtcNow.AddMinutes(-1), OrderAmount = 350m,
                    HasOtherWaiterOrders = true, OtherWaiterOrderCount = 1,
                },
            },
        }));

        var session = new AuthSession(new InMemorySecureStore());
        session.Start(TestData.Login("waiter1", roles: Roles.Waiter));
        var nav = Substitute.For<INavigationService>();
        var vm = new DashboardViewModel(reports, new FakeRealtimeClient(), session, nav,
            Substitute.For<IDevicesApi>(), Substitute.For<IOrdersApi>(), floor, Substitute.For<IAuditApi>(),
            new NoticeCenter(new ImmediateDispatcher()), Substitute.For<IMenuCache>());

        await vm.OnNavigatedToAsync(null);

        vm.IsWaiterView.Should().BeTrue();
        vm.HasMyTables.Should().BeTrue();
        vm.MyTables.Should().HaveCount(2);
        vm.MyTables.Select(t => t.TableLabel).Should().Equal("T01", "T04");
        vm.MyTables[1].NoteText.Should().Be("+1 other waiter order");
        vm.Cards.Single(c => c.Title == "My tables").Value.Should().Be("2");
        vm.Cards.Single(c => c.Title == "My tables").Parameter.Should().Be(TableMapViewModel.MyTablesMode);

        await vm.OpenMyTableCommand.ExecuteAsync(vm.MyTables[0]);
        await nav.Received(1).NavigateToAsync("tables", 1);
        vm.Dispose();
    }

    [Fact]
    public async Task OrderOverview_SelectAllRespectsFilters_UsesServerSummary_AndExpandsDetails()
    {
        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<TableMapDto>.Ok(new TableMapDto { ServerTimeUtc = DateTime.UtcNow }));

        var row1 = new TableOverviewRowDto
        {
            TableId = 1, TableCode = "T01", SectionId = 10, SectionName = "Ground",
            TableStatus = TableStatus.Preparing, GuestCount = 4, ActiveOrderCount = 1,
            AssignedWaiterSummary = "Asha", FoodValue = 400m, ParcelCharges = 20m, GstAmount = 21m,
            BilledTotalValue = 441m, TotalOrderValue = 441m, PaidAmount = 0m, OutstandingAmount = 441m,
            BillStatusSummary = "Open bill", PaymentStatusSummary = "Unpaid", KitchenStatusSummary = "Preparing",
            Orders = new[]
            {
                new TableOverviewOrderDto
                {
                    OrderId = 50, OrderNumber = 1050, TableId = 1, TableCode = "T01",
                    WaiterId = 7, WaiterName = "Asha", GuestCount = 4, Status = OrderStatus.Preparing,
                    KitchenStatusSummary = "Preparing", OpenedAtUtc = DateTime.UtcNow.AddMinutes(-12),
                    HasFinalizedOrOpenBills = true, BillStatus = "Open bill", PaymentStatus = "Unpaid",
                    FoodValue = 400m, ParcelCharges = 20m, GstAmount = 21m, BilledTotalValue = 441m,
                    TotalOrderValue = 441m, OutstandingAmount = 441m,
                    SeatGroups = new[] { new SeatGroupStatusDto { SeatCode = "T01A", ItemCount = 1, Quantity = 2, KitchenStatus = KitchenOrderStatus.Preparing } },
                    Items = new[] { new TableOverviewItemDto { OrderItemId = 99, DisplayName = "Idli", PortionName = "Plate", SeatCode = "T01A", Quantity = 2, UnitPrice = 210m, LineTotal = 420m, KitchenStatus = KitchenOrderStatus.Preparing } },
                },
            },
        };
        var row2 = new TableOverviewRowDto
        {
            TableId = 2, TableCode = "T02", SectionId = 20, SectionName = "Patio",
            TableStatus = TableStatus.Available, GuestCount = 0, ActiveOrderCount = 0,
        };

        floor.GetTableOverviewAsync(Arg.Any<IReadOnlyCollection<int>?>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var ids = ci.ArgAt<IReadOnlyCollection<int>?>(0) ?? Array.Empty<int>();
                var selected = new[] { row1, row2 }.Where(r => ids.Contains(r.TableId)).ToList();
                return ApiResult<TableOrderOverviewDto>.Ok(new TableOrderOverviewDto
                {
                    ServerTimeUtc = DateTime.UtcNow,
                    Tables = new[] { row1, row2 },
                    Summary = new TableOverviewSummaryDto
                    {
                        SelectedTableCount = selected.Count,
                        ActiveTableCount = selected.Count(r => r.ActiveOrderCount > 0),
                        GuestCount = selected.Sum(r => r.GuestCount),
                        ActiveOrderCount = selected.Sum(r => r.ActiveOrderCount),
                        FoodValue = selected.Sum(r => r.FoodValue),
                        ParcelCharges = selected.Sum(r => r.ParcelCharges),
                        GstAmount = selected.Sum(r => r.GstAmount),
                        BilledTotalValue = selected.Sum(r => r.BilledTotalValue),
                        TotalOrderValue = selected.Sum(r => r.TotalOrderValue),
                        OutstandingAmount = selected.Sum(r => r.OutstandingAmount),
                    },
                });
            });

        var session = new AuthSession(new InMemorySecureStore());
        session.Start(TestData.Login("admin", roles: Roles.Admin));
        var vm = new TableMapViewModel(floor, Substitute.For<IOrdersApi>(), Substitute.For<ILocalDraftStore>(),
            new FakeRealtimeClient(), Substitute.For<INavigationService>(), session, Substitute.For<IDialogService>(), Substitute.For<INotificationService>());

        await vm.OnNavigatedToAsync(TableMapViewModel.OverviewMode);
        vm.IsOverviewMode.Should().BeTrue();
        vm.Overview.Rows.Should().HaveCount(2);

        // Filter to Ground section before hitting SelectAll: only T01 should be selected.
        vm.Overview.SelectedSectionFilter = vm.Overview.SectionFilters.Single(f => f.SectionId == 10);
        await vm.Overview.SelectAllCommand.ExecuteAsync(null);

        vm.Overview.SelectedTableCount.Should().Be(1);
        vm.Overview.FoodValueText.Should().Contain("400");
        vm.Overview.TotalBreakdownText.Should().Contain("Billed:");

        // Expand order detail & verify item/seat fields.
        vm.Overview.Rows.Single().ToggleExpandCommand.Execute(null);
        vm.Overview.Rows.Single().IsExpanded.Should().BeTrue();
        vm.Overview.Rows.Single().Orders.Single().SeatGroups.Should().ContainSingle(g => g.Text.Contains("T01A"));
        vm.Overview.Rows.Single().Orders.Single().Items.Should().ContainSingle(i => i.DisplayName == "Idli" && i.PortionText == "Plate");

        await vm.Overview.ClearSelectionCommand.ExecuteAsync(null);
        vm.Overview.SelectedTableCount.Should().Be(0);
        vm.Dispose();
    }
}
