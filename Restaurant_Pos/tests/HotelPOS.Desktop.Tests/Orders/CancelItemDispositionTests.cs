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

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 19 wave B: STK-002 - cancelling a line the kitchen has not started asks for the reason and what happens to the portion
// (back to kitchen stock, or waste); a started dish is always written off, so it only asks for the reason (and a manager's approval).
public sealed class CancelItemDispositionTests
{
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();

    [Fact]
    public async Task ANotStartedLine_AsksTheReasonAndTheChoice_AndRestocksByDefault()
    {
        _dialogs.PromptTwoWayAsync("Cancel item", Arg.Any<string>(), "Return to kitchen stock", "Waste", Arg.Any<string>()).Returns(("guest left", false));
        var details = await OpenAsync();

        await details.CancelItemCommand.ExecuteAsync(Line(31, started: false));

        await _orders.Received(1).CancelItemAsync(1, 31,
            Arg.Is<CancelOrderItemRequest>(r => r.Reason == "guest left" && r.Disposition == StockDisposition.Restock), Arg.Any<CancellationToken>());
        _notifications.Received(1).Success(Arg.Is<string>(m => m.Contains("cancelled")));
    }

    [Fact]
    public async Task ChoosingWaste_SendsTheWasteDisposition()
    {
        _dialogs.PromptTwoWayAsync("Cancel item", Arg.Any<string>(), "Return to kitchen stock", "Waste", Arg.Any<string>()).Returns(("dropped", true));
        var details = await OpenAsync();

        await details.CancelItemCommand.ExecuteAsync(Line(31, started: false));

        await _orders.Received(1).CancelItemAsync(1, 31, Arg.Is<CancelOrderItemRequest>(r => r.Disposition == StockDisposition.Waste && r.Reason == "dropped"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task KeepingTheItem_SendsNothing()
    {
        _dialogs.PromptTwoWayAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>()).Returns(((string, bool)?)null);
        var details = await OpenAsync();

        await details.CancelItemCommand.ExecuteAsync(Line(31, started: false));

        await _orders.DidNotReceiveWithAnyArgs().CancelItemAsync(default, default, default!);
    }

    [Fact]
    public async Task AStartedDish_GetsOnlyTheReasonPrompt_NoRestockChoice_AndGoesThroughAmendWithApproval()
    {
        _dialogs.PromptAsync("Cancel item", Arg.Any<string>(), "Cancel item", Arg.Any<bool>(), Arg.Any<string>()).Returns("allergy");
        _dialogs.RequestApprovalAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(new HotelPOS.Contracts.Billing.ManagerApprovalDto { ApproverUsername = "mgr", ApproverPassword = "x" });
        _orders.AmendItemAsync(1, 31, Arg.Any<AmendItemRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1 }));
        var details = await OpenAsync();

        await details.CancelItemCommand.ExecuteAsync(Line(31, started: true));

        await _dialogs.DidNotReceiveWithAnyArgs().PromptTwoWayAsync(default!, default!, default!, default!, default!);
        await _orders.Received(1).AmendItemAsync(1, 31, Arg.Is<AmendItemRequest>(r => r.Kind == AmendKind.Cancel && r.Reason == "allergy" && r.Approval != null), Arg.Any<CancellationToken>());
        await _orders.DidNotReceiveWithAnyArgs().CancelItemAsync(default, default, default!);
    }

    [Fact]
    public async Task AStartedDish_WithoutTheManagersApproval_IsNotCancelled()
    {
        _dialogs.PromptAsync("Cancel item", Arg.Any<string>(), "Cancel item", Arg.Any<bool>(), Arg.Any<string>()).Returns("allergy");
        _dialogs.RequestApprovalAsync(Arg.Any<string>(), Arg.Any<string>()).Returns((HotelPOS.Contracts.Billing.ManagerApprovalDto?)null);
        var details = await OpenAsync();

        await details.CancelItemCommand.ExecuteAsync(Line(31, started: true));

        await _orders.DidNotReceiveWithAnyArgs().AmendItemAsync(default, default, default!);
    }

    [Fact]
    public async Task ALineThatCannotBeCancelled_AsksNothing()
    {
        var details = await OpenAsync();

        await details.CancelItemCommand.ExecuteAsync(Line(31, started: false) with { CanCancel = false });

        await _dialogs.DidNotReceiveWithAnyArgs().PromptTwoWayAsync(default!, default!, default!, default!, default!);
        await _orders.DidNotReceiveWithAnyArgs().CancelItemAsync(default, default, default!);
    }

    private async Task<TableDetailsViewModel> OpenAsync()
    {
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
        {
            Id = 1, OrderNumber = 1005, TableId = 5, TableCode = "T05", WaiterId = 7, WaiterName = "Arun", Status = OrderStatus.Preparing, RowVersion = "RV1", GuestCount = 2,
        }));
        _orders.CancelItemAsync(1, Arg.Any<int>(), Arg.Any<CancelOrderItemRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1 }));
        var vm = new TableDetailsViewModel(Substitute.For<IFloorApi>(), _orders, Substitute.For<ILocalDraftStore>(), Substitute.For<INavigationService>(),
            _dialogs, _notifications, _ => { }, () => Task.CompletedTask, canTakeOrders: true, currentUserId: 7);
        vm.Show(new TableTileViewModel(new TableDto
        {
            Id = 5, Code = "T05", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = TableStatus.Preparing, IsActive = true, GuestCount = 2, CurrentOrderId = 1, RowVersion = "v1",
        }, DateTime.UtcNow));
        await vm.ReloadOrderAsync();
        return vm;
    }

    private static OrderLineViewModel Line(int id, bool started) =>
        new(id, "Butter Naan", string.Empty, "50.00", IsCancelled: false, CanCancel: true, Quantity: 1, TicketStatus: started ? KitchenOrderStatus.Preparing : KitchenOrderStatus.New);
}
