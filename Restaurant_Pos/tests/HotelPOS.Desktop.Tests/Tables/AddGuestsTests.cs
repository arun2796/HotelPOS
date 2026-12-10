using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Tables;

// Client UAT 2026-12-09 (merged tables): Table 02, Bill A on C1/C2, two more customers join. "Add guests to Bill A" adds C3/C4 to that same order (one
// change-chairs call with the guest count, never a create), and "New customer · Bill B" stays the separate way to an independent order.
// On joined tables the panel offers the free chairs of every table of the party.
public sealed class AddGuestsTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();

    private static ChairDto Chair(int tableId, string code, int number, ChairStatus status = ChairStatus.Free, string? letter = null, int? orderId = null) =>
        new() { Id = tableId * 100 + number, TableId = tableId, TableCode = code, Number = number, Status = status, BillLetter = letter, ActiveOrderId = orderId };

    // T02, four chairs: Bill A (order 1, #1010) holds C1 and C2; C3 and C4 are free.
    private static TableDto T02BillA() => new()
    {
        Id = 2, Code = "T02", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = TableStatus.Preparing, IsActive = true, GuestCount = 2, RowVersion = "v1",
        CurrentOrderId = 1,
        Chairs = new[] { Chair(2, "T02", 1, ChairStatus.Occupied, "A", 1), Chair(2, "T02", 2, ChairStatus.Occupied, "A", 1), Chair(2, "T02", 3), Chair(2, "T02", 4) },
        BillLetters = new[]
        {
            new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, OrderNumber = 1010, ChairNumbers = new[] { 1, 2 } },
            new BillLetterDto { Letter = "B", State = BillLetterState.Free },
        },
    };

    private static OrderDetailDto BillA(int guests = 2, params int[] chairIds) => new()
    {
        Id = 1, OrderNumber = 1010, TableId = 2, TableCode = "T02", BillLetter = "A", WaiterId = 7, Status = OrderStatus.Preparing, CanModify = true, RowVersion = "RV1",
        GuestCount = guests,
        Chairs = (chairIds.Length == 0 ? new[] { 201, 202 } : chairIds)
            .Select(id => new OrderChairDto { ChairId = id, ChairNumber = id % 100, TableId = id / 100, TableCode = $"T0{id / 100}", IsActive = true }).ToList(),
    };

    private TableDetailsViewModel Details(TableTileViewModel tile, IEnumerable<TableTileViewModel>? all = null)
    {
        var tiles = all?.ToList() ?? new List<TableTileViewModel> { tile };
        var vm = new TableDetailsViewModel(Substitute.For<IFloorApi>(), _orders, Substitute.For<ILocalDraftStore>(), _navigation,
            Substitute.For<IDialogService>(), _notifications, _ => { }, () => Task.CompletedTask, canTakeOrders: true, currentUserId: 7,
            mergeCandidates: () => tiles);
        vm.Show(tile);
        return vm;
    }

    [Fact]
    public async Task BillAOnC1C2_AddGuests_TakesC3C4ForThatSameOrder_WithFourGuests_NeverCreatesBillB()
    {
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(BillA()));
        _orders.ChangeChairsAsync(1, Arg.Any<ChangeOrderChairsRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(BillA(4, 201, 202, 203, 204)));
        var details = Details(new TableTileViewModel(T02BillA(), Now));
        await details.ReloadOrderAsync();

        details.ShowAddGuests.Should().BeTrue();
        details.AddGuestsText.Should().Be("Add guests to Bill A");
        details.NewOrderText.Should().Be("New customer · Bill B · 2 free chairs", "the other way on is named apart: a separate bill");
        details.GroupSummaryText.Should().Be("T02 · Bill A · #1010 · 2 guests · 2 of 4 chairs allocated · 2 free");

        details.OpenAddGuestsCommand.Execute(null);
        details.IsAddGuestsOpen.Should().BeTrue();
        details.AddGuestChairs.Select(c => (c.Label, c.IsSelected, c.IsFree)).Should().Equal(
            ("T02-C1", true, false), ("T02-C2", true, false), ("T02-C3", false, true), ("T02-C4", false, true));
        details.ConfirmAddGuestsCommand.CanExecute(null).Should().BeFalse("nothing picked yet");
        details.AddGuestChairs[2].IsSelected = true;
        details.AddGuestChairs[3].IsSelected = true;
        details.AddGuestsSummary.Should().Contain("2 guests + 2 = 4 guests on one bill");

        await details.ConfirmAddGuestsCommand.ExecuteAsync(null);

        await _orders.Received(1).ChangeChairsAsync(1, Arg.Is<ChangeOrderChairsRequest>(r =>
            r.AddChairIds.SequenceEqual(new[] { 203, 204 }) && r.RemoveChairIds.Count == 0 && r.GuestCount == 4 && r.RowVersion == "RV1"), Arg.Any<CancellationToken>());
        await _orders.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default);
        await _navigation.DidNotReceiveWithAnyArgs().NavigateToPageAsync<OrderBuilderViewModel>(default);
        details.IsAddGuestsOpen.Should().BeFalse();
        _notifications.Received(1).Success(Arg.Is<string>(s => s.Contains("Bill A (#1010)") && s.Contains("T02-C3, T02-C4") && s.Contains("4 guests now")));
    }

    [Fact]
    public async Task AChairTakenMeanwhile_IsReported_AndThePanelReloads_WithNothingCreated()
    {
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(BillA()));
        _orders.ChangeChairsAsync(1, Arg.Any<ChangeOrderChairsRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.ChairConflict, "Chair T02-C3 was just taken by Bill B."));
        var details = Details(new TableTileViewModel(T02BillA(), Now));
        await details.ReloadOrderAsync();
        details.OpenAddGuestsCommand.Execute(null);
        details.AddGuestChairs[2].IsSelected = true;

        await details.ConfirmAddGuestsCommand.ExecuteAsync(null);

        details.ErrorMessage.Should().Contain("T02-C3");
        details.IsAddGuestsOpen.Should().BeTrue("the waiter picks again from what is really free");
        await _orders.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default);
    }

    [Fact]
    public async Task TenGuestsOnTwoEmptyJoinedTables_OpenOneNewOrder_InsteadOfBeingRefusedByThePrimarysFourSeats()
    {
        var t05 = new TableDto
        {
            Id = 5, Code = "T05", SectionId = 1, Capacity = 4, Status = TableStatus.Available, IsActive = true, RowVersion = "v1", MergedTableCodes = new[] { "T06" }, MergedTableIds = new[] { 6 }, TableGroupId = 2,
            Chairs = Enumerable.Range(1, 4).Select(n => Chair(5, "T05", n)).ToList(),
        };
        var t06 = new TableDto
        {
            Id = 6, Code = "T06", SectionId = 1, Capacity = 6, Status = TableStatus.Occupied, IsActive = true, RowVersion = "v1", MergedIntoTableId = 5, MergedIntoTableCode = "T05", TableGroupId = 2,
            Chairs = Enumerable.Range(1, 6).Select(n => Chair(6, "T06", n)).ToList(),
        };
        var tile = new TableTileViewModel(t05, Now);
        var details = Details(tile, new[] { tile, new TableTileViewModel(t06, Now) });
        details.GuestInput = "10";

        await details.NewOrderCommand.ExecuteAsync(null);

        details.ErrorMessage.Should().BeNull();
        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<object?>(p => p is OrderBuilderContext && ((OrderBuilderContext)p).GuestCount == 10 && ((OrderBuilderContext)p).TableId == 5));

        details.GuestInput = "11";
        await details.NewOrderCommand.ExecuteAsync(null);
        details.ErrorMessage.Should().Be("Tables T05 + T06 seat 10. Seat 10 guests, or join another table for the rest.");
    }

    [Fact]
    public async Task AtTheBill_AddGuestsIsNotOffered()
    {
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(BillA() with { Status = OrderStatus.BillRequested }));
        var details = Details(new TableTileViewModel(T02BillA(), Now));
        await details.ReloadOrderAsync();

        details.ShowAddGuests.Should().BeFalse();
    }

    [Fact]
    public async Task JoinedTables_ThePanelOffersTheFreeChairsOfEveryTable_NamedByTable_AndTheSummaryCountsBoth()
    {
        var t01 = new TableDto
        {
            Id = 1, Code = "T01", SectionId = 1, Capacity = 4, Status = TableStatus.Preparing, IsActive = true, CurrentOrderId = 1, GuestCount = 4, RowVersion = "v1",
            MergedTableCodes = new[] { "T02" }, MergedTableIds = new[] { 2 }, TableGroupId = 9,
            Chairs = Enumerable.Range(1, 4).Select(n => Chair(1, "T01", n, ChairStatus.Occupied, "A", 1)).ToList(),
        };
        var t02 = new TableDto
        {
            Id = 2, Code = "T02", SectionId = 1, Capacity = 6, Status = TableStatus.Occupied, IsActive = true, MergedIntoTableId = 1, MergedIntoTableCode = "T01", TableGroupId = 9, RowVersion = "v1",
            Chairs = Enumerable.Range(1, 6).Select(n => Chair(2, "T02", n)).ToList(),
        };
        var order = BillA(4, 101, 102, 103, 104) with { TableId = 1, TableCode = "T01" };
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(order));
        _orders.ChangeChairsAsync(1, Arg.Any<ChangeOrderChairsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(order with { GuestCount = 10 }));
        var tile1 = new TableTileViewModel(t01, Now);
        var details = Details(tile1, new[] { tile1, new TableTileViewModel(t02, Now) });
        await details.ReloadOrderAsync();

        details.GroupSummaryText.Should().Be("T01 + T02 · Bill A · #1010 · 4 guests · 4 of 10 chairs allocated · 6 free");
        details.OpenAddGuestsCommand.Execute(null);
        details.AddGuestChairs.Select(c => c.Label).Should().Equal("T01-C1", "T01-C2", "T01-C3", "T01-C4", "T02-C1", "T02-C2", "T02-C3", "T02-C4", "T02-C5", "T02-C6");
        foreach (var free in details.AddGuestChairs.Where(c => c.IsFree))
        {
            free.IsSelected = true;
        }

        await details.ConfirmAddGuestsCommand.ExecuteAsync(null);

        await _orders.Received(1).ChangeChairsAsync(1, Arg.Is<ChangeOrderChairsRequest>(r =>
            r.AddChairIds.SequenceEqual(new[] { 201, 202, 203, 204, 205, 206 }) && r.GuestCount == 10), Arg.Any<CancellationToken>());
    }

    // ---- Client UAT 2026-12-10: the Add guests panel's readouts (header, counts, per-table sections, chip states) ----

    [Fact]
    public async Task SingleTableExistingBill_PanelReadoutsFollowTheSelection()
    {
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(BillA()));
        // C4 is reserved for somebody else: it counts in the capacity but is not free.
        var table = T02BillA() with { Chairs = new[] { Chair(2, "T02", 1, ChairStatus.Occupied, "A", 1), Chair(2, "T02", 2, ChairStatus.Occupied, "A", 1), Chair(2, "T02", 3), Chair(2, "T02", 4, ChairStatus.Reserved) } };
        var details = Details(new TableTileViewModel(table, Now));
        await details.ReloadOrderAsync();
        details.OpenAddGuestsCommand.Execute(null);

        details.AddGuestsText.Should().Be("Add guests to Bill A");
        details.AddGuestsIdentityText.Should().Be("Order #1010 · T02");
        details.AddGuestTables.Should().ContainSingle();
        details.AddGuestTables[0].Header.Should().Be("Table T02 · 4 chairs");
        details.AddGuestTables[0].AutomationId.Should().Be("AddGuestsTable_T02");
        details.AddGuestTables[0].Chairs.Select(c => (c.ShortLabel, c.PickStateText)).Should().Equal(("C1", "On bill"), ("C2", "On bill"), ("C3", "Free"), ("C4", "Reserved"));
        (details.AddGuestsExisting, details.AddGuestsCapacity, details.AddGuestsNewlySelected, details.AddGuestsUpdatedTotal, details.AddGuestsRemainingFree)
            .Should().Be((2, 4, 0, 2, 1));
        details.ConfirmAddGuestsText.Should().Be("Confirm guests");

        var raised = new List<string?>();
        details.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        details.AddGuestChairs[2].IsSelected = true;

        (details.AddGuestsNewlySelected, details.AddGuestsUpdatedTotal, details.AddGuestsRemainingFree).Should().Be((1, 3, 0));
        details.ConfirmAddGuestsText.Should().Be("Confirm 1 guest");
        details.AddGuestTables[0].Chairs[2].PickStateText.Should().Be("Selected");
        details.AddGuestTables[0].Chairs[2].PickIcon.Should().NotBe(details.AddGuestTables[0].Chairs[0].PickIcon, "selected and on-bill chairs differ by icon too, not only colour");
        raised.Should().Contain(new[] { nameof(TableDetailsViewModel.AddGuestsNewlySelected), nameof(TableDetailsViewModel.AddGuestsUpdatedTotal), nameof(TableDetailsViewModel.AddGuestsRemainingFree), nameof(TableDetailsViewModel.ConfirmAddGuestsText) });
    }

    [Fact]
    public async Task MergedTables_ChairsAreGroupedPerTable_AndTheCountsSpanBoth()
    {
        var t01 = new TableDto
        {
            Id = 1, Code = "T01", SectionId = 1, Capacity = 4, Status = TableStatus.Preparing, IsActive = true, CurrentOrderId = 1, GuestCount = 4, RowVersion = "v1",
            MergedTableCodes = new[] { "T02" }, MergedTableIds = new[] { 2 }, TableGroupId = 9,
            Chairs = Enumerable.Range(1, 4).Select(n => Chair(1, "T01", n, ChairStatus.Occupied, "A", 1)).ToList(),
        };
        var t02 = new TableDto
        {
            Id = 2, Code = "T02", SectionId = 1, Capacity = 6, Status = TableStatus.Occupied, IsActive = true, MergedIntoTableId = 1, MergedIntoTableCode = "T01", TableGroupId = 9, RowVersion = "v1",
            Chairs = Enumerable.Range(1, 6).Select(n => n == 6 ? Chair(2, "T02", n, ChairStatus.Cleaning) : Chair(2, "T02", n)).ToList(),
        };
        var order = BillA(4, 101, 102, 103, 104) with { TableId = 1, TableCode = "T01", OrderNumber = 1012 };
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(order));
        var tile1 = new TableTileViewModel(t01, Now);
        var details = Details(tile1, new[] { tile1, new TableTileViewModel(t02, Now) });
        await details.ReloadOrderAsync();
        details.OpenAddGuestsCommand.Execute(null);

        details.AddGuestsIdentityText.Should().Be("Order #1012 · T01 + T02");
        details.AddGuestTables.Select(g => g.Header).Should().Equal("Table T01 · 4 chairs", "Table T02 · 6 chairs");
        details.AddGuestTables.Select(g => g.AutomationId).Should().Equal("AddGuestsTable_T01", "AddGuestsTable_T02");
        details.AddGuestTables[0].Chairs.Should().OnlyContain(c => c.PickStateText == "On bill" && !c.IsFree);
        details.AddGuestTables[1].Chairs.Select(c => c.PickStateText).Should().Equal("Free", "Free", "Free", "Free", "Free", "Cleaning");
        (details.AddGuestsExisting, details.AddGuestsCapacity, details.AddGuestsNewlySelected, details.AddGuestsUpdatedTotal, details.AddGuestsRemainingFree)
            .Should().Be((4, 10, 0, 4, 5), "ten chairs over both tables, four on the bill, five free, one being cleaned");

        details.AddGuestTables[1].Chairs[0].IsSelected = true;
        details.AddGuestTables[1].Chairs[1].IsSelected = true;

        (details.AddGuestsNewlySelected, details.AddGuestsUpdatedTotal, details.AddGuestsRemainingFree).Should().Be((2, 6, 3));
        details.ConfirmAddGuestsText.Should().Be("Confirm 2 guests");
        details.AddGuestChairs.Should().HaveCount(10);
    }
}
