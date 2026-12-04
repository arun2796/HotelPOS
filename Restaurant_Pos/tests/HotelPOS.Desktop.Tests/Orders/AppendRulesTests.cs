using System.Net;
using System.Text.Json;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 6 merge step: the desktop builder uses what the server says when items cannot be added (ORD-010, AO3, ORD-008).
public sealed partial class OrderBuilderViewModelTests
{
    private const int MyUserId = 3;

    private static OrderDetailDto Existing(OrderStatus status, int waiterId = MyUserId) => new()
    {
        Id = 7, OrderNumber = 1007, TableId = 5, TableCode = "T05", BillLetter = "A", WaiterId = waiterId, WaiterName = "Arun", GuestCount = 2,
        Status = status, RowVersion = "RV1", CanModify = status is OrderStatus.Submitted or OrderStatus.Preparing,
    };

    private static ApiResult<OrderDetailDto> Refused(string code, string reason, int currentItems = 2) => new()
    {
        Success = false,
        Message = "Refused by the server.",
        Errors = new[] { new ApiError(code, "Refused by the server.") },
        StatusCode = HttpStatusCode.Conflict,
        ErrorData = JsonSerializer.SerializeToElement(new AppendConflictDto { OrderRowVersion = "RV9", Reason = reason, CurrentItemsCount = currentItems }, PosJson.Options),
    };

    private static OrderBuilderContext AppendContext() => new(5, "T05", OrderBuilderMode.AppendItems, 2, OrderId: 7, OrderNumber: 1007);

    private async Task<OrderBuilderViewModel> OpenAppendAsync(OrderDetailDto existing, params ApiResult<OrderDetailDto>[] appendAnswers)
    {
        _orders.GetAsync(7, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(existing));
        var answers = appendAnswers.Append(ApiResult<OrderDetailDto>.Ok(existing)).ToArray();
        _orders.AppendItemsAsync(7, Arg.Any<AppendOrderItemsRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(answers[0], answers.Skip(1).ToArray());
        _orders.WithdrawBillAsync(7, Arg.Any<WithdrawBillRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(existing with { Status = OrderStatus.Served, RowVersion = "RV10" }));
        _orders.CreateSupplementalAsync(7, Arg.Any<AppendOrderItemsRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(existing with { Id = 8, OrderNumber = 1008, ParentOrderId = 7, Status = OrderStatus.Submitted }));

        var cache = Substitute.For<IMenuCache>();
        cache.Menu.Returns(Menu);
        var system = Substitute.For<ISystemApi>();
        system.GetPublicSettingsAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto>()));
        var session = Substitute.For<IAuthSession>();
        session.User.Returns(new CurrentUserDto { Id = MyUserId, Username = "arun", DisplayName = "Arun", Roles = new[] { Roles.Waiter }, Permissions = new[] { Permissions.OrdersCreate } });
        var vm = new OrderBuilderViewModel(cache, _orders, system, _drafts, new OrderSubmitter(NullLogger<OrderSubmitter>.Instance), _navigation, _dialogs,
            Substitute.For<INotificationService>(), _preferences, session: session);
        await vm.OnNavigatedToAsync(AppendContext());
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);
        return vm;
    }

    private int OrderReads() => _orders.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IOrdersApi.GetAsync));

    private List<Guid> AppendKeys() => _orders.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IOrdersApi.AppendItemsAsync))
        .Select(c => (Guid)c.GetArguments()[2]!)
        .ToList();

    [Fact]
    public async Task AppendConflict_KeepsTheCart_ReloadsTheOrder_AndReviewAndResendIsANewOperation()
    {
        var vm = await OpenAppendAsync(Existing(OrderStatus.Preparing), Refused(ErrorCodes.ConcurrencyConflict, AppendConflictReasons.Changed, currentItems: 3));

        var readsBefore = OrderReads();
        await vm.SendCommand.ExecuteAsync(null);

        vm.AppendRefusal.Should().Contain("changed on another device").And.Contain("3 items");
        vm.ShowReviewAndResend.Should().BeTrue();
        vm.Cart.Should().ContainSingle("the new items are kept");
        OrderReads().Should().BeGreaterThan(readsBefore, "the order is read again to show what is on it now");

        await vm.ReviewAndResendCommand.ExecuteAsync(null);

        var keys = AppendKeys();
        keys.Should().HaveCount(2);
        keys[1].Should().NotBe(keys[0], "the refused send spent its key");
        vm.AppendRefusal.Should().BeNull();
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Tables, 5);
    }

    [Fact]
    public async Task AppendWhileBillRequested_OffersWithdraw_ToTheOrdersWaiter_WithAReason()
    {
        var vm = await OpenAppendAsync(Existing(OrderStatus.BillRequested), Refused(ErrorCodes.WithdrawBillFirst, AppendConflictReasons.BillRequested));
        _dialogs.PromptAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string>()).Returns("Guest wants dessert");

        await vm.SendCommand.ExecuteAsync(null);
        vm.AppendRefusal.Should().Contain("bill");
        vm.CanWithdrawBill.Should().BeTrue();
        vm.CanSendSupplemental.Should().BeFalse();

        await vm.WithdrawBillCommand.ExecuteAsync(null);

        await _orders.Received(1).WithdrawBillAsync(7, Arg.Is<WithdrawBillRequest>(r => r.Reason == "Guest wants dessert" && r.RowVersion == "RV9"), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        vm.AppendRefusal.Should().BeNull();
        vm.Cart.Should().ContainSingle();
    }

    [Fact]
    public async Task AppendWhileBillRequested_OnAnotherWaitersOrder_DoesNotOfferWithdraw()
    {
        var vm = await OpenAppendAsync(Existing(OrderStatus.BillRequested, waiterId: MyUserId + 1), Refused(ErrorCodes.WithdrawBillFirst, AppendConflictReasons.BillRequested));

        await vm.SendCommand.ExecuteAsync(null);

        vm.CanWithdrawBill.Should().BeFalse();
    }

    [Fact]
    public async Task AppendRefused_InvoiceFinalized_SaysAManagerMustReopen()
    {
        var vm = await OpenAppendAsync(Existing(OrderStatus.Billed), Refused(ErrorCodes.InvoiceFinalized, AppendConflictReasons.InvoiceFinalized));

        await vm.SendCommand.ExecuteAsync(null);

        vm.AppendRefusal.Should().Contain("manager");
        vm.CanWithdrawBill.Should().BeFalse();
        vm.CanSendSupplemental.Should().BeFalse();
        vm.ShowReviewAndResend.Should().BeFalse();
    }

    [Fact]
    public async Task AppendRefused_OrderPaid_SendsTheItemsAsASupplementalOrder()
    {
        // The order looked open when the builder opened; it was paid at the counter before the items were sent.
        var vm = await OpenAppendAsync(Existing(OrderStatus.Served), Refused(ErrorCodes.OrderPaid, AppendConflictReasons.Paid));

        await vm.SendCommand.ExecuteAsync(null);
        vm.AppendRefusal.Should().Contain("paid");
        vm.CanSendSupplemental.Should().BeTrue();

        await vm.SendSupplementalCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateSupplementalAsync(7, Arg.Is<AppendOrderItemsRequest>(r => r.Items.Single().MenuItemId == 20), Arg.Is<Guid>(g => g != Guid.Empty), Arg.Any<CancellationToken>());
        AppendKeys().Should().ContainSingle("the paid order is never appended to again");
        await _navigation.Received(1).NavigateToAsync(ModuleRegistry.Tables, 5);
    }

    [Fact]
    public async Task HeldOrder_Submit_CarriesAnIdempotencyKey()
    {
        ServeHeld(Held(new OrderItemDto { Id = 1, MenuItemId = 20, ItemName = "Butter Naan", Quantity = 2, UnitPrice = 50m, Status = OrderItemStatus.Draft }));
        var vm = await OpenAsync(context: HeldContext());

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).SubmitAsync(7, Arg.Is<Guid>(g => g != Guid.Empty), Arg.Any<CancellationToken>());
    }
}

public sealed partial class OrderBuilderViewModelTests
{
    [Fact]
    public async Task Builder_OnAPaidOrder_SendsASupplementalOrder_NotAnAppend()
    {
        var vm = await OpenAppendAsync(Existing(OrderStatus.Paid));

        vm.SendText.Should().Contain("Bill A+");
        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateSupplementalAsync(7, Arg.Any<AppendOrderItemsRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        AppendKeys().Should().BeEmpty();
    }
}

// Phase 6 merge step: the table panel offers Withdraw bill request (AO3) and Add items for a paid order (supplemental order).
public sealed class TableDetailsAppendRulesTests
{
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();

    private TableDetailsViewModel Details(OrderStatus status, int waiterId = 7)
    {
        _orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
        {
            Id = 1, OrderNumber = 1005, TableId = 5, TableCode = "T05", WaiterId = waiterId, WaiterName = "Arun", Status = status, RowVersion = "RV1", GuestCount = 2,
        }));
        var vm = new TableDetailsViewModel(Substitute.For<HotelPOS.Desktop.Services.Api.IFloorApi>(), _orders, Substitute.For<ILocalDraftStore>(), _navigation,
            _dialogs, Substitute.For<INotificationService>(), _ => { }, () => Task.CompletedTask, canTakeOrders: true, currentUserId: 7);
        vm.Show(new TableTileViewModel(new HotelPOS.Contracts.Floor.TableDto
        {
            Id = 5, Code = "T05", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = TableStatus.Billing, IsActive = true, GuestCount = 2, CurrentOrderId = 1, RowVersion = "v1",
        }, DateTime.UtcNow));
        return vm;
    }

    [Fact]
    public async Task WithdrawBill_IsOfferedToTheOrdersWaiter_AndPostsTheReasonAndVersion()
    {
        var details = Details(OrderStatus.BillRequested);
        await details.ReloadOrderAsync();
        _dialogs.PromptAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>(), Arg.Any<string>()).Returns("Guest wants dessert");
        _orders.WithdrawBillAsync(1, Arg.Any<WithdrawBillRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1, Status = OrderStatus.Served }));

        details.ShowWithdrawBill.Should().BeTrue();
        await details.WithdrawBillCommand.ExecuteAsync(null);

        await _orders.Received(1).WithdrawBillAsync(1, Arg.Is<WithdrawBillRequest>(r => r.Reason == "Guest wants dessert" && r.RowVersion == "RV1"), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithdrawBill_IsNotOfferedOnAnotherWaitersOrder()
    {
        var details = Details(OrderStatus.BillRequested, waiterId: 8);
        await details.ReloadOrderAsync();

        details.ShowWithdrawBill.Should().BeFalse();
    }

    [Fact]
    public async Task APaidOrder_OffersAddItems_WhichOpensTheBuilderForASupplementalOrder()
    {
        var details = Details(OrderStatus.Paid);
        await details.ReloadOrderAsync();

        details.ShowAddSupplemental.Should().BeTrue();
        details.ShowAddItems.Should().BeFalse();
        await details.AddSupplementalCommand.ExecuteAsync(null);

        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(Arg.Is<OrderBuilderContext>(c => c.Mode == OrderBuilderMode.AppendItems && c.OrderId == 1));
    }
}
