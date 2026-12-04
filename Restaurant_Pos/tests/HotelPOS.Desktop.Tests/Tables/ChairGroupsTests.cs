using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Tables;

// Phase 4 Task 9 (TC3, UX9, FLR-011): the desktop table tile says how many are seated and which bills; the details show each chair with its
// state and the buttons for Mark departed, Release chair and Mark chairs clean, gated like the server.
public sealed class ChairGroupsTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private readonly IFloorApi _floor = Substitute.For<IFloorApi>();
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();

    private static ChairDto Chair(int number, ChairStatus status, string? letter = null, int? orderId = null) =>
        new() { Id = 50 + number, TableId = 5, TableCode = "T05", Number = number, Status = status, BillLetter = letter, ActiveOrderId = orderId };

    private static TableDto Table(params ChairDto[] chairs) => new()
    {
        Id = 5, Code = "T05", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = TableStatus.Preparing, IsActive = true, GuestCount = 3, RowVersion = "v1",
        Chairs = chairs,
        BillLetters = new[]
        {
            new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, ChairNumbers = new[] { 1, 2 } },
            new BillLetterDto { Letter = "B", State = BillLetterState.Locked, ChairNumbers = new[] { 3 } },
            new BillLetterDto { Letter = "C", State = BillLetterState.Free },
        },
    };

    // One group (Bill A, own order 1) is seated: the details open its order by themselves.
    private static TableDto OneGroup(params ChairDto[] chairs) => Table(chairs) with
    {
        CurrentOrderId = 1,
        BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, ChairNumbers = new[] { 1, 2 } } },
    };

    private static readonly ChairDto[] ThreeSeated =
    {
        Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Occupied, "B"), Chair(4, ChairStatus.Free),
    };

    private TableDetailsViewModel Details(TableTileViewModel tile, bool canTakeOrders = true, bool isManager = false, int? userId = 7)
    {
        var vm = new TableDetailsViewModel(_floor, _orders, Substitute.For<ILocalDraftStore>(), Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(), _notifications, _ => { }, () => Task.CompletedTask, canTakeOrders, isManager, currentUserId: userId);
        vm.Show(tile);
        return vm;
    }

    private static OrderDetailDto Order(OrderStatus status, bool canModify, int waiterId = 7, params int[] chairIds) => new()
    {
        Id = 1, OrderNumber = 1005, TableId = 5, TableCode = "T05", WaiterId = waiterId, WaiterName = "Arun", Status = status, CanModify = canModify, RowVersion = "RV1",
        Chairs = chairIds.Select(id => new OrderChairDto { Id = id, OrderId = 1, ChairId = id, ChairNumber = id - 50, TableId = 5, TableCode = "T05", IsActive = true }).ToList(),
    };

    private void ServerReturns(OrderDetailDto order) =>
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(order));

    [Fact]
    public void Tile_SaysHowManyAreSeated_AndWhichBills_AndFollowsChairEvents()
    {
        var tile = new TableTileViewModel(Table(ThreeSeated), Now);
        tile.SeatedText.Should().Be("3/4 seated · A B");

        var applied = tile.Apply(new ChairStatusChangedEvent { TableId = 5, TableCode = "T05", ChairId = 54, ChairNumber = 4, Status = ChairStatus.Occupied, BillLetter = "C", OccurredAtUtc = Now.AddSeconds(5) });

        applied.Should().BeTrue();
        tile.SeatedText.Should().Be("4/4 seated · A B C");
        tile.Apply(new ChairStatusChangedEvent { TableId = 5, TableCode = "T05", ChairId = 51, ChairNumber = 1, Status = ChairStatus.PaidSeated, BillLetter = "A", OccurredAtUtc = Now.AddSeconds(8) });
        tile.Chairs.Single(c => c.Number == 1).Status.Should().Be(ChairStatus.PaidSeated);
        tile.SeatedText.Should().Be("4/4 seated · A B C", "a paid group still sits");
        tile.Apply(new ChairStatusChangedEvent { TableId = 5, TableCode = "T05", ChairId = 51, ChairNumber = 1, Status = ChairStatus.Free, OccurredAtUtc = Now.AddSeconds(2) })
            .Should().BeFalse("an older event is ignored");
    }

    [Fact]
    public void Tile_WithoutChairs_ShowsNoSeatedText()
    {
        new TableTileViewModel(Table() with { BillLetters = Array.Empty<BillLetterDto>() }, Now).SeatedText.Should().BeEmpty();
    }

    [Fact]
    public void ChairChips_CarryTheLabelStateIconAndBill()
    {
        var chairs = new[] { Chair(1, ChairStatus.PaidSeated, "A", 1), Chair(2, ChairStatus.Cleaning), Chair(3, ChairStatus.Occupied, "B"), Chair(4, ChairStatus.Free) };
        var details = Details(new TableTileViewModel(Table(chairs), Now));

        var chips = details.ChairChips;

        chips.Select(c => c.Label).Should().Equal("C1", "C2", "C3", "C4");
        chips[0].StatusText.Should().Be("Paid, still seated");
        chips[0].Icon.Should().Be("check");
        chips[0].BillLetter.Should().Be("A");
        chips[1].StatusText.Should().Be("Cleaning");
        chips[1].Icon.Should().Be("clock");
        chips[2].StatusText.Should().Be("Occupied");
        chips[2].Caption.Should().Be("C3 · Bill B");
        chips[3].Caption.Should().Be("C4");
    }

    [Fact]
    public async Task TappingAChip_OpensTheGroupTheServerNamed_AndOtherwiseSaysWhoseBillItIs()
    {
        ServerReturns(Order(OrderStatus.Preparing, true, 7, 51, 52));
        var details = Details(new TableTileViewModel(Table(ThreeSeated), Now));

        await details.TapChairCommand.ExecuteAsync(details.ChairChips.Single(c => c.Label == "C3"));
        _notifications.Received(1).Info("Occupied — Bill B");

        await details.TapChairCommand.ExecuteAsync(details.ChairChips.Single(c => c.Label == "C1"));
        await _orders.Received().GetAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MarkDeparted_ForAPaidGroup_CallsTheServer_ForTheOwnerOrAManagerOnly()
    {
        var tile = new TableTileViewModel(OneGroup(Chair(1, ChairStatus.PaidSeated, "A", 1), Chair(2, ChairStatus.Free)), Now);
        ServerReturns(Order(OrderStatus.Paid, canModify: false, waiterId: 7, 51));
        _orders.MarkDepartedAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(OrderStatus.Completed, false, 7)));
        var owner = Details(tile);
        await owner.ReloadOrderAsync();

        owner.ShowMarkDeparted.Should().BeTrue();
        await owner.MarkDepartedCommand.ExecuteAsync(null);
        await _orders.Received(1).MarkDepartedAsync(1, Arg.Any<CancellationToken>());

        var stranger = Details(tile, userId: 8);
        await stranger.ReloadOrderAsync();
        stranger.ShowMarkDeparted.Should().BeFalse("another waiter's group");
        var manager = Details(tile, isManager: true, userId: 8);
        await manager.ReloadOrderAsync();
        manager.ShowMarkDeparted.Should().BeTrue();
        var noOrders = Details(tile, canTakeOrders: false);
        await noOrders.ReloadOrderAsync();
        noOrders.ShowMarkDeparted.Should().BeFalse("orders.create is needed, like on the server");
    }

    [Fact]
    public async Task ReleaseChair_OfAGroupWithSeveralChairs_PostsLeft_AndNeverForTheLastChair()
    {
        var tile = new TableTileViewModel(OneGroup(Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Occupied, "B"), Chair(4, ChairStatus.Free)), Now);
        ServerReturns(Order(OrderStatus.Preparing, canModify: true, waiterId: 7, 51, 52));
        _orders.ChangeChairsAsync(1, Arg.Any<ChangeOrderChairsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(OrderStatus.Preparing, true, 7, 51)));
        var details = Details(tile);
        await details.ReloadOrderAsync();

        details.ShowReleaseChair.Should().BeTrue();
        var chip = details.ChairChips.Single(c => c.Label == "C2");
        chip.CanRelease.Should().BeTrue();
        details.ChairChips.Single(c => c.Label == "C3").CanRelease.Should().BeFalse("it is another group's chair");
        await details.ReleaseChairCommand.ExecuteAsync(chip);

        await _orders.Received(1).ChangeChairsAsync(1, Arg.Is<ChangeOrderChairsRequest>(r =>
            r.RemoveChairIds.SequenceEqual(new[] { 52 }) && r.AddChairIds.Count == 0 && r.Reason == ChairReleaseReason.Left && r.RowVersion == "RV1"), Arg.Any<CancellationToken>());

        ServerReturns(Order(OrderStatus.Preparing, canModify: true, waiterId: 7, 51));
        var last = Details(tile);
        await last.ReloadOrderAsync();
        last.ShowReleaseChair.Should().BeFalse("a group keeps at least one chair");
        last.ChairChips.Should().OnlyContain(c => !c.CanRelease);
    }

    [Fact]
    public async Task MarkChairsClean_OnlyWhenSomeChairIsCleaning_AndCallsTheServerWithThoseChairs()
    {
        var tile = new TableTileViewModel(Table(Chair(1, ChairStatus.Cleaning), Chair(2, ChairStatus.Cleaning), Chair(3, ChairStatus.Free)) with { BillLetters = Array.Empty<BillLetterDto>(), Status = TableStatus.Cleaning, GuestCount = null }, Now);
        _floor.MarkChairsCleanAsync(5, Arg.Any<MarkChairsCleanRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableDto>.Ok(Table(Chair(1, ChairStatus.Free))));
        var details = Details(tile);

        details.ShowCleanChairs.Should().BeTrue();
        await details.MarkChairsCleanCommand.ExecuteAsync(null);

        await _floor.Received(1).MarkChairsCleanAsync(5, Arg.Is<MarkChairsCleanRequest>(r => r.ChairIds.SequenceEqual(new[] { 51, 52 })), Arg.Any<CancellationToken>());
        Details(new TableTileViewModel(Table(ThreeSeated), Now)).ShowCleanChairs.Should().BeFalse();
        Details(tile, canTakeOrders: false).ShowCleanChairs.Should().BeFalse();
    }
}
