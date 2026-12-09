using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Tables;

// Owner UAT 2026-12-08, defects UAT-01 and UAT-04. The table payloads below are the shapes the server really sends:
// - UAT-01: Table 01, Bill A on C1/C2 (CurrentOrderId = A), C3/C4 free. Android could start Bill B on C3; the desktop hid New order.
// - UAT-04: Table 02 after Bill A paid: CurrentOrderId null, no active bill letter, C1/C2/C4 PaidSeated naming order A. The desktop never
//   opened that order, so Mark departed was unreachable, and offered Release table, which freed the table but left the chairs PaidSeated.
public sealed class PartialTableAndPaidSeatedTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    private readonly IFloorApi _floor = Substitute.For<IFloorApi>();
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();

    private static ChairDto Chair(int number, ChairStatus status, string? letter = null, int? orderId = null, int tableId = 1, string code = "T01") =>
        new() { Id = tableId * 10 + number, TableId = tableId, TableCode = code, Number = number, Status = status, BillLetter = letter, ActiveOrderId = orderId, ActiveOrderNumber = orderId is null ? null : 1000 + orderId };

    private static BillLetterDto Free(string letter) => new() { Letter = letter, State = BillLetterState.Free };

    private static OrderDetailDto Order(int id, OrderStatus status, bool canModify, params int[] chairNumbers) => new()
    {
        Id = id, OrderNumber = 1000 + id, TableId = 1, TableCode = "T01", WaiterId = 7, WaiterName = "Arun", Status = status, CanModify = canModify, RowVersion = "RV" + id,
        BillLetter = id == 1 ? "A" : "B", GuestCount = chairNumbers.Length,
        Chairs = chairNumbers.Select(n => new OrderChairDto { Id = n, OrderId = id, ChairId = 10 + n, ChairNumber = n, TableId = 1, TableCode = "T01", IsActive = true }).ToList(),
    };

    // Table 01: Bill A (order 1) on C1/C2 is with the kitchen; C3/C4 free.
    private static TableDto PartlyOccupied() => new()
    {
        Id = 1, Code = "T01", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = TableStatus.Preparing, IsActive = true, GuestCount = 2, RowVersion = "v1",
        CurrentOrderId = 1, CurrentOrderNumber = 1001,
        Chairs = new[] { Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Free), Chair(4, ChairStatus.Free) },
        BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, OrderNumber = 1001, WaiterId = 7, ChairNumbers = new[] { 1, 2 } }, Free("B"), Free("C"), Free("D") },
    };

    // The table after Bill A paid with ReleaseChairsOn = Departure: no active group, the chairs still name the paid order.
    private static TableDto PaidSeated(TableStatus status = TableStatus.Occupied) => new()
    {
        Id = 1, Code = "T01", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = status, IsActive = true, GuestCount = 3, RowVersion = "v2",
        Chairs = new[] { Chair(1, ChairStatus.PaidSeated, "A", 1), Chair(2, ChairStatus.PaidSeated, "A", 1), Chair(3, ChairStatus.Free), Chair(4, ChairStatus.PaidSeated, "A", 1) },
        BillLetters = new[] { Free("A"), Free("B"), Free("C"), Free("D") },
    };

    private TableDetailsViewModel Details(TableTileViewModel tile, bool canTakeOrders = true, bool isManager = false, bool isCashier = false, int? userId = 7)
    {
        var vm = new TableDetailsViewModel(_floor, _orders, Substitute.For<ILocalDraftStore>(), _navigation,
            Substitute.For<IDialogService>(), Substitute.For<INotificationService>(), _ => { }, () => Task.CompletedTask, canTakeOrders, isManager, isCashier, currentUserId: userId);
        vm.Show(tile);
        return vm;
    }

    private void ServerHas(params OrderDetailDto[] orders)
    {
        foreach (var order in orders)
        {
            _orders.GetAsync(order.Id, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(order));
        }
    }

    [Fact]
    public async Task UAT01_PartlyOccupiedTable_OffersContinueAndANewOrderOnTheFreeChairs()
    {
        ServerHas(Order(1, OrderStatus.Preparing, canModify: true, 1, 2));
        var details = Details(new TableTileViewModel(PartlyOccupied(), Now));
        await details.ReloadOrderAsync();

        details.ShowAddItems.Should().BeTrue("Bill A can be continued");
        details.ShowNewOrder.Should().BeTrue("C3 and C4 are free, so another customer group can sit there");
        details.NewOrderText.Should().StartWith("New customer").And.EndWith("2 free chairs", "a new order on the free chairs is a separate customer group (Bill B), named apart from Add guests");
        details.ShowRelease.Should().BeFalse();

        await details.NewOrderCommand.ExecuteAsync(null);

        // A new order, never Bill A: no order id, one guest so the builder preselects C3 (the waiter can tap C4 too).
        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<OrderBuilderContext>(c =>
            c.TableId == 1 && c.Mode == OrderBuilderMode.NewOrder && c.OrderId == null && c.GuestCount == 1));
    }

    [Fact]
    public async Task UAT01_GuestsKeyedForTheNewGroup_AreUsed_AndCannotExceedTheFreeChairs()
    {
        ServerHas(Order(1, OrderStatus.Preparing, canModify: true, 1, 2));
        var details = Details(new TableTileViewModel(PartlyOccupied(), Now));
        await details.ReloadOrderAsync();

        details.ShowKeypad.Should().BeTrue("the new group's guests are keyed in like on a free table");
        details.DigitCommand.Execute("3");
        await details.NewOrderCommand.ExecuteAsync(null);
        details.ErrorMessage.Should().Contain("2 free chairs");
        await _navigation.DidNotReceive().NavigateToPageAsync<OrderBuilderViewModel>(Arg.Any<OrderBuilderContext>());

        details.ClearInputCommand.Execute(null);
        details.DigitCommand.Execute("2");
        await details.NewOrderCommand.ExecuteAsync(null);
        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<OrderBuilderContext>(c => c.GuestCount == 2 && c.OrderId == null));
    }

    [Fact]
    public async Task UAT01_NoNewOrder_WhenNoChairIsFree_OrForAJoinedParty_OrWithoutOrderRights()
    {
        ServerHas(Order(1, OrderStatus.Preparing, canModify: true, 1, 2, 3, 4));
        var full = PartlyOccupied() with { Chairs = new[] { Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Occupied, "A", 1), Chair(4, ChairStatus.Occupied, "A", 1) } };
        var details = Details(new TableTileViewModel(full, Now));
        await details.ReloadOrderAsync();
        details.ShowNewOrder.Should().BeFalse("every chair is taken");

        // A joined party (MT2) owns all chairs of its tables: the server refuses a second order there, so the button is not offered.
        var joined = Details(new TableTileViewModel(PartlyOccupied() with { TableGroupId = 9, GroupTableCodes = new[] { "T01", "T02" } }, Now));
        await joined.ReloadOrderAsync();
        joined.ShowNewOrder.Should().BeFalse();

        var viewer = Details(new TableTileViewModel(PartlyOccupied(), Now), canTakeOrders: false);
        await viewer.ReloadOrderAsync();
        viewer.ShowNewOrder.Should().BeFalse();
    }

    [Fact]
    public async Task UAT04_PaidSeatedGroup_IsOpenedFromTheChairs_AndOffersMarkDeparted_NotRelease()
    {
        ServerHas(Order(1, OrderStatus.Paid, canModify: false, 1, 2, 4));
        var details = Details(new TableTileViewModel(PaidSeated(), Now));
        await details.ReloadOrderAsync();

        details.Order.Should().NotBeNull("the only group at the table is the paid one; its chairs name the order");
        details.Order!.Id.Should().Be(1);
        details.ShowMarkDeparted.Should().BeTrue();
        details.ShowRelease.Should().BeFalse("releasing the table would leave the paid group's chairs held");
        details.ShowOccupy.Should().BeFalse();
        details.ShowNewOrder.Should().BeTrue("C3 is free");
        details.GroupChoices.Should().ContainSingle(g => g.OrderId == 1 && g.Text.Contains("chairs 1,2,4") && g.Text.Contains("paid, still seated"));
        details.HasGroupChoices.Should().BeTrue();
    }

    [Fact]
    public async Task UAT04_TableAlreadyShownAvailable_WithPaidSeatedChairs_StillLeadsToMarkDeparted()
    {
        // The state the owner's screenshot shows (released by Release table before this fix): Available, three chairs still PaidSeated.
        ServerHas(Order(1, OrderStatus.Paid, canModify: false, 1, 2, 4));
        _orders.MarkDepartedAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(1, OrderStatus.Completed, false)));
        var details = Details(new TableTileViewModel(PaidSeated(TableStatus.Available), Now));
        await details.ReloadOrderAsync();

        details.ShowMarkDeparted.Should().BeTrue();
        details.ShowOccupy.Should().BeFalse("three chairs are not free");
        await details.MarkDepartedCommand.ExecuteAsync(null);
        await _orders.Received(1).MarkDepartedAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UAT04_PaidGroupBesideAnActiveGroup_TappingItsChairOpensIt()
    {
        // Bill B (order 2) still eats on C3; Bill A paid and sits on C1/C2/C4.
        var table = PaidSeated() with
        {
            Status = TableStatus.Preparing, CurrentOrderId = 2, CurrentOrderNumber = 1002,
            Chairs = new[] { Chair(1, ChairStatus.PaidSeated, "A", 1), Chair(2, ChairStatus.PaidSeated, "A", 1), Chair(3, ChairStatus.Occupied, "B", 2), Chair(4, ChairStatus.PaidSeated, "A", 1) },
            BillLetters = new[] { Free("A"), new BillLetterDto { Letter = "B", State = BillLetterState.Mine, OrderId = 2, OrderNumber = 1002, WaiterId = 7, ChairNumbers = new[] { 3 } }, Free("C"), Free("D") },
        };
        ServerHas(Order(1, OrderStatus.Paid, canModify: false, 1, 2, 4), Order(2, OrderStatus.Preparing, canModify: true, 3));
        var details = Details(new TableTileViewModel(table, Now));
        await details.ReloadOrderAsync();
        details.Order!.Id.Should().Be(2, "the active group opens by default");
        details.GroupChoices.Select(g => g.OrderId).Should().BeEquivalentTo(new int?[] { 1, 2 });

        await details.TapChairCommand.ExecuteAsync(details.ChairChips.Single(c => c.Label == "C4"));

        details.Order!.Id.Should().Be(1, "the tap chose the paid group");
        details.ShowMarkDeparted.Should().BeTrue();
        details.ShowNewOrder.Should().BeFalse("no chair is free");

        // A new table read (realtime) keeps the chosen group while its chairs are still at the table.
        details.OnTableChanged();
        details.Order!.Id.Should().Be(1);
    }

    [Fact]
    public async Task UAT04_MarkDeparted_FollowsTheServerCapability_SoTheCashierCanUseItToo()
    {
        ServerHas(Order(1, OrderStatus.Paid, canModify: false, 1, 2, 4) with { WaiterId = 3 });
        _orders.GetCapabilitiesAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<CapabilitiesDto>.Ok(new CapabilitiesDto { EntityType = "order", EntityId = 1, Actions = new[] { OrderActions.MarkDeparted } }));
        var cashier = Details(new TableTileViewModel(PaidSeated(), Now), isCashier: true, userId: 9);
        await cashier.ReloadOrderAsync();
        cashier.ShowMarkDeparted.Should().BeTrue("the server grants it");

        _orders.GetCapabilitiesAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<CapabilitiesDto>.Ok(new CapabilitiesDto { EntityType = "order", EntityId = 1, Actions = Array.Empty<string>() }));
        var stranger = Details(new TableTileViewModel(PaidSeated(), Now), userId: 8);
        await stranger.ReloadOrderAsync();
        stranger.ShowMarkDeparted.Should().BeFalse("the server does not grant it");
    }
}
