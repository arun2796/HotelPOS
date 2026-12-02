using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Tables;

// Phase 5 Task 5 (MT7): "Combine orders" shows what would happen before anything is sent, and confirms with the versions the screen saw.
public sealed class CombineOrdersTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private readonly IFloorApi _floor = Substitute.For<IFloorApi>();
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();

    private static TableTileViewModel Tile() => new(new TableDto
    {
        Id = 5, Code = "T05", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = TableStatus.Preparing, IsActive = true, GuestCount = 2, CurrentOrderId = 1, RowVersion = "v1",
    }, Now);

    private static OrderDetailDto Order(OrderStatus status, bool canModify = true) => new()
    {
        Id = 1, OrderNumber = 1005, TableId = 5, TableCode = "T05", WaiterId = 7, WaiterName = "Arun", Status = status, CanModify = canModify, RowVersion = "RV1", GuestCount = 2,
    };

    private TableDetailsViewModel Details(bool canTakeOrders = true)
    {
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(OrderStatus.Preparing)));
        var vm = new TableDetailsViewModel(_floor, _orders, Substitute.For<ILocalDraftStore>(), Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(), _notifications, _ => { }, () => Task.CompletedTask, canTakeOrders, currentUserId: 7);
        vm.Show(Tile());
        return vm;
    }

    private static ConsolidationPreviewDto Preview(bool can = true) => new()
    {
        TargetOrderId = 1, TargetOrderNumber = 1005, CanConsolidate = can, BlockedReason = can ? null : "An order that has a payment cannot be combined with another one.",
        LinesMoved = 2, QuantityMoved = 3, GuestsAfter = 4,
        Sources = new[] { new ConsolidationSourceDto { OrderId = 2, OrderNumber = 1006, TableCode = "T06", GuestCount = 2, ItemCount = 2 } },
        Tickets = new[] { new ConsolidationTicketDto { TicketId = 8, TicketNumber = "1006-1-MAIN", FromOrderId = 2, Status = KitchenOrderStatus.Preparing } },
        Warnings = new[] { "Table T06 is freed once its order is combined." },
        RowVersions = new Dictionary<int, string> { [1] = "RV1", [2] = "RV2" },
    };

    private void ServerOffers(ConsolidationPreviewDto preview)
    {
        _orders.GetActiveAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<OrderSummaryDto>>.Ok(new List<OrderSummaryDto>
        {
            new() { Id = 1, OrderNumber = 1005, OrderType = OrderType.DineIn, TableCode = "T05", Status = OrderStatus.Preparing },
            new() { Id = 2, OrderNumber = 1006, OrderType = OrderType.DineIn, TableCode = "T06", Status = OrderStatus.Preparing, GuestCount = 2 },
            new() { Id = 3, OrderNumber = 1007, OrderType = OrderType.DineIn, TableCode = "T07", Status = OrderStatus.Draft },
        }));
        _orders.GetConsolidationPreviewAsync(1, Arg.Is<IReadOnlyList<int>>(l => l.SequenceEqual(new[] { 2 })), Arg.Any<CancellationToken>()).Returns(ApiResult<ConsolidationPreviewDto>.Ok(preview));
    }

    [Fact]
    public async Task Combine_ShowsThePreviewFirst_AndConfirmSendsTheVersionsAndAReason()
    {
        ServerOffers(Preview());
        _orders.ConsolidateAsync(Arg.Any<ConsolidateOrdersRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(OrderStatus.Preparing)));
        var details = Details();
        await details.ReloadOrderAsync();

        details.ShowCombine.Should().BeTrue();
        await details.CombineCommand.ExecuteAsync(null);
        details.IsCombineOpen.Should().BeTrue();
        details.CombineChoices.Select(c => c.OrderId).Should().Equal(new[] { 2 }, "not the order itself, and not a draft");

        await details.TogglePickCommand.ExecuteAsync(details.CombineChoices[0]);

        details.CombinePreviewText.Should().Contain("2 lines").And.Contain("1 kitchen ticket").And.Contain("4 guests").And.Contain("T06");
        details.CombineWarnings.Should().ContainSingle().Which.Should().Contain("T06 is freed");
        details.CanConfirmCombine.Should().BeTrue();
        await _orders.DidNotReceive().ConsolidateAsync(Arg.Any<ConsolidateOrdersRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());

        await details.ConfirmCombineCommand.ExecuteAsync(null);

        await _orders.Received(1).ConsolidateAsync(Arg.Is<ConsolidateOrdersRequest>(r =>
            r.TargetOrderId == 1 && r.SourceOrderIds.SequenceEqual(new[] { 2 }) && r.RowVersions[2] == "RV2" && r.RowVersions[1] == "RV1" && r.Reason.Length > 0), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        details.IsCombineOpen.Should().BeFalse();
        _notifications.Received(1).Success(Arg.Is<string>(s => s.Contains("#1005")));
    }

    [Fact]
    public async Task Combine_ABlockedPreview_CannotBeConfirmed()
    {
        ServerOffers(Preview(can: false));
        var details = Details();
        await details.ReloadOrderAsync();
        await details.CombineCommand.ExecuteAsync(null);

        await details.TogglePickCommand.ExecuteAsync(details.CombineChoices[0]);

        details.CombineBlockedReason.Should().Contain("payment");
        details.CanConfirmCombine.Should().BeFalse();
        await details.ConfirmCombineCommand.ExecuteAsync(null);
        await _orders.DidNotReceive().ConsolidateAsync(Arg.Any<ConsolidateOrdersRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Combine_IsOfferedOnlyToThoseWhoTakeOrders_AndOnlyOnAnActiveOrder()
    {
        var noOrders = Details(canTakeOrders: false);
        await noOrders.ReloadOrderAsync();
        noOrders.ShowCombine.Should().BeFalse("orders.create is needed, like on the server");

        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Order(OrderStatus.Paid, canModify: false)));
        var paid = new TableDetailsViewModel(_floor, _orders, Substitute.For<ILocalDraftStore>(), Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(), _notifications, _ => { }, () => Task.CompletedTask, canTakeOrders: true, currentUserId: 7);
        paid.Show(Tile());
        await paid.ReloadOrderAsync();
        paid.ShowCombine.Should().BeFalse();
    }
}
