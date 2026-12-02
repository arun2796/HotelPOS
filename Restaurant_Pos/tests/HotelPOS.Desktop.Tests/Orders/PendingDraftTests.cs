using System.IO;
using System.Text.Json;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 6 Task 3 (RT-002, DRF-006, ORD-009): hold and send have their own keys; a send that may have reached the server is shown as
// such, retried with the same key and body, or looked up - never guessed.
public sealed partial class OrderBuilderViewModelTests
{
    private static OrderSubmitter Offline() => new(Array.Empty<TimeSpan>(), NullLogger<OrderSubmitter>.Instance);

    private static OrderDetailDto Received(int id = 1, OrderStatus status = OrderStatus.Submitted) =>
        new() { Id = id, OrderNumber = 1000 + id, TableId = 5, Status = status, RowVersion = "RV" + id };

    private void AddNaan(OrderBuilderViewModel vm)
    {
        vm.SelectedCategory = vm.Categories[1];
        vm.AddItemCommand.Execute(vm.Items[0]);
    }

    private void NothingByKey() =>
        _orders.GetByKeyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.NotFound, "No order"));

    [Fact]
    public async Task HoldThenSend_UseDifferentKeys()
    {
        var keys = new List<Guid>();
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Do<Guid>(keys.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"), ApiResult<OrderDetailDto>.Ok(Received()));
        NothingByKey();
        var vm = await OpenAsync(Offline());
        AddNaan(vm);

        await vm.SaveDraftCommand.ExecuteAsync(null);
        await vm.SendCommand.ExecuteAsync(null);

        keys.Should().HaveCount(2);
        keys[1].Should().NotBe(keys[0], "a send never replays the hold's key");
        await _orders.Received(1).GetByKeyAsync(keys[0], Arg.Any<CancellationToken>());
        await _orders.Received(1).CreateAsync(Arg.Is<CreateOrderRequest>(r => r.Submit), keys[1], Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HoldThenSend_UnknownHoldOutcome_SubmitsTheHeldOrderOnce()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"));
        _orders.GetByKeyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Received(9, OrderStatus.Draft)));
        _orders.ReplaceItemsAsync(9, Arg.Any<ReplaceOrderItemsRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Received(9, OrderStatus.Draft)));
        _orders.SubmitAsync(9, Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Received(9)));
        var vm = await OpenAsync(Offline());
        AddNaan(vm);
        await vm.SaveDraftCommand.ExecuteAsync(null);

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        await _orders.Received(1).SubmitAsync(9, Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        _drafts.HasDraftForTable(0, 5).Should().BeFalse("the held order is sent: nothing is left on this terminal");
    }

    [Fact]
    public async Task ARestoredUnconfirmedSend_ReplaysTheStoredRequestWithTheSameKey_EvenThoughTheScreenWouldBuildAnother()
    {
        var key = Guid.NewGuid();
        var stored = new CreateOrderRequest { TableId = 5, GuestCount = 3, Submit = true, Items = new[] { new OrderItemInput { MenuItemId = 20, Quantity = 1 } } };
        _drafts.Save(new LocalDraft
        {
            Key = DraftKey.DineInNew(0, 5), TableId = 5, TableCode = "T05", Mode = OrderBuilderMode.NewOrder, GuestCount = 4,
            PendingKey = key, PendingRequest = JsonSerializer.Serialize(stored, PosJson.Options),
            Lines = new[] { new DraftLine { MenuItemId = 20, Name = "Butter Naan", UnitPrice = 50m, Quantity = 1 } },
        });
        Guid? usedKey = null;
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Do<Guid>(k => usedKey = k), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Received()));
        var vm = await OpenAsync();

        await vm.SendCommand.ExecuteAsync(null);

        usedKey.Should().Be(key);
        await _orders.Received(1).CreateAsync(Arg.Is<CreateOrderRequest>(r => r.GuestCount == 3 && r.Submit), key, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChangedAfterAnUnconfirmedSend_TheKeyIsLookedUp_AndWhenTheServerNeverSawIt_ANewKeyIsUsed()
    {
        var keys = new List<Guid>();
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Do<Guid>(keys.Add), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"), ApiResult<OrderDetailDto>.Ok(Received()));
        NothingByKey();
        var vm = await OpenAsync(Offline());
        AddNaan(vm);
        await vm.SendCommand.ExecuteAsync(null);
        AddNaan(vm);

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).GetByKeyAsync(keys[0], Arg.Any<CancellationToken>());
        keys.Should().HaveCount(2);
        keys[1].Should().NotBe(keys[0]);
        await _orders.Received(1).CreateAsync(Arg.Is<CreateOrderRequest>(r => r.Items.Single().Quantity == 2), keys[1], Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ChangedAfterAnUnconfirmedSend_WhenTheServerHasIt_NothingIsSentAgain()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"));
        _orders.GetByKeyAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(Received(4)));
        var vm = await OpenAsync(Offline());
        AddNaan(vm);
        await vm.SendCommand.ExecuteAsync(null);
        AddNaan(vm);

        await vm.SendCommand.ExecuteAsync(null);

        await _orders.Received(1).CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>());
        _drafts.HasDraftForTable(0, 5).Should().BeFalse();
        await _navigation.Received().NavigateToAsync(ModuleRegistry.Tables, 5);
    }

    [Fact]
    public async Task ARefusedSend_RecordsWhyInTheDraft_SoTheListCanShowIt()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.BusinessRule, "Butter Naan is sold out."));
        var vm = await OpenAsync();
        AddNaan(vm);

        await vm.SendCommand.ExecuteAsync(null);

        var stored = _drafts.Load(DraftKey.DineInNew(0, 5))!;
        stored.LastError.Should().Be("Butter Naan is sold out.");
        stored.State.Should().Be(DraftState.Failed);
        stored.PendingKey.Should().BeNull();
    }

    [Fact]
    public async Task AnUnconfirmedSend_ShowsAsWaitingForConfirmation_WithItsRequestStored()
    {
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"));
        var vm = await OpenAsync(Offline());
        AddNaan(vm);

        await vm.SendCommand.ExecuteAsync(null);

        var stored = _drafts.Load(DraftKey.DineInNew(0, 5))!;
        stored.State.Should().Be(DraftState.WaitingForConfirmation);
        JsonSerializer.Deserialize<CreateOrderRequest>(stored.PendingRequest!, PosJson.Options)!.Submit.Should().BeTrue();
        stored.PendingKind.Should().Be(PendingSendKind.Send);
    }
}

/// <summary>The draft list on the Orders screen: states, Retry with the same key and body, Check status, Resume, Discard.</summary>
public sealed class DraftListViewModelTests : IDisposable
{
    private const int Waiter = 7;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hotelpos-draftlist-" + Guid.NewGuid().ToString("N"));
    private readonly LocalDraftStore _store;
    private readonly IOrdersApi _orders = Substitute.For<IOrdersApi>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();
    private readonly DraftListViewModel _list;

    public DraftListViewModelTests()
    {
        _store = new LocalDraftStore(new AppPaths("test", _root, _root), NullLogger<LocalDraftStore>.Instance);
        _list = new DraftListViewModel(_store, _orders, _navigation, Waiter);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static LocalDraft Draft(DraftKey key, Guid? pendingKey = null, string? request = null, string? error = null) => new()
    {
        Key = key, TableId = key.TableId ?? 0, TableCode = key.TableId is { } t ? "T0" + t : string.Empty, GuestCount = 2, Mode = OrderBuilderMode.NewOrder,
        PendingKey = pendingKey, PendingRequest = request, LastError = error,
        Lines = new[] { new DraftLine { MenuItemId = 20, Name = "Butter Naan", UnitPrice = 50m, Quantity = 1 } },
    };

    private static string Body() => JsonSerializer.Serialize(new CreateOrderRequest
    {
        TableId = 5, GuestCount = 2, Submit = true, Items = new[] { new OrderItemInput { MenuItemId = 20, Quantity = 1 } },
    }, PosJson.Options);

    [Fact]
    public void TheList_ShowsUnsent_WaitingForConfirmation_AndFailedWithItsMessage()
    {
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 1)));
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 2), pendingKey: Guid.NewGuid(), request: Body()));
        _store.Save(Draft(DraftKey.Takeaway(Waiter, Guid.NewGuid()), error: "Butter Naan is sold out."));

        _list.Reload();

        var rows = _list.Rows.ToDictionary(r => r.State);
        rows[DraftState.Unsent].StateText.Should().Be("Unsent draft");
        rows[DraftState.WaitingForConfirmation].StateText.Should().Be("Waiting for confirmation");
        rows[DraftState.WaitingForConfirmation].CanRetry.Should().BeTrue();
        rows[DraftState.WaitingForConfirmation].CanDiscard.Should().BeFalse("a send that may be in the kitchen is not thrown away from here");
        rows[DraftState.Failed].StateText.Should().Be("Failed");
        rows[DraftState.Failed].Message.Should().Be("Butter Naan is sold out.");
        rows[DraftState.Unsent].CanRetry.Should().BeFalse();
        _list.HasDrafts.Should().BeTrue();
    }

    [Fact]
    public async Task Retry_ResendsTheStoredRequest_WithTheSameKeyAndBody_AndClearsTheDraftWhenConfirmed()
    {
        var key = Guid.NewGuid();
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 5), pendingKey: key, request: Body()));
        Guid? usedKey = null;
        CreateOrderRequest? usedBody = null;
        _orders.CreateAsync(Arg.Do<CreateOrderRequest>(b => usedBody = b), Arg.Do<Guid>(k => usedKey = k), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 1, OrderNumber = 1001, Status = OrderStatus.Submitted }));
        _list.Reload();

        await _list.RetryCommand.ExecuteAsync(_list.Rows.Single());

        usedKey.Should().Be(key);
        JsonSerializer.Serialize(usedBody, PosJson.Options).Should().Be(Body());
        _list.Rows.Should().BeEmpty();
        _list.StatusMessage.Should().Contain("1001");
    }

    [Fact]
    public async Task Retry_ADefiniteRefusal_BecomesFailed_AndKeepsTheItems()
    {
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 5), pendingKey: Guid.NewGuid(), request: Body()));
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.BusinessRule, "Butter Naan is sold out."));
        _list.Reload();

        await _list.RetryCommand.ExecuteAsync(_list.Rows.Single());

        var row = _list.Rows.Single();
        (row.State, row.Message).Should().Be((DraftState.Failed, "Butter Naan is sold out."));
        var stored = _store.Load(DraftKey.DineInNew(Waiter, 5))!;
        (stored.PendingKey, stored.PendingRequest).Should().Be((null, null));
        stored.Lines.Should().ContainSingle();
    }

    [Fact]
    public async Task Retry_WhenStillOffline_KeepsTheKeyAndTheRequest()
    {
        var key = Guid.NewGuid();
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 5), pendingKey: key, request: Body()));
        _orders.CreateAsync(Arg.Any<CreateOrderRequest>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.ConnectionFailure("offline"));
        _list.Reload();

        await _list.RetryCommand.ExecuteAsync(_list.Rows.Single());

        _list.Rows.Single().State.Should().Be(DraftState.WaitingForConfirmation);
        _store.Load(DraftKey.DineInNew(Waiter, 5))!.PendingKey.Should().Be(key);
    }

    [Fact]
    public async Task CheckStatus_WhenTheServerHasIt_ClearsTheDraft_AndWhenItHasNot_MakesItUnsent()
    {
        var found = Guid.NewGuid();
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 1), pendingKey: found, request: Body()));
        _store.Save(Draft(DraftKey.DineInNew(Waiter, 2), pendingKey: Guid.NewGuid(), request: Body()));
        _orders.GetByKeyAsync(found, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto { Id = 4, OrderNumber = 1004, Status = OrderStatus.Submitted }));
        _orders.GetByKeyAsync(Arg.Is<Guid>(k => k != found), Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Fail(ErrorCodes.NotFound, "No order"));
        _list.Reload();

        await _list.CheckStatusCommand.ExecuteAsync(_list.Rows.Single(r => r.Title.Contains("T01")));
        _list.Rows.Should().ContainSingle("the server has the order: nothing left to send");

        await _list.CheckStatusCommand.ExecuteAsync(_list.Rows.Single());
        _list.Rows.Single().State.Should().Be(DraftState.Unsent);
        _store.Load(DraftKey.DineInNew(Waiter, 2))!.PendingKey.Should().BeNull();
    }

    [Fact]
    public async Task Resume_OpensTheBuilderOnThatDraft_AndDiscardRemovesAnUnsentOne()
    {
        var id = Guid.NewGuid();
        _store.Save(Draft(DraftKey.Takeaway(Waiter, id)) with { OrderType = OrderType.Takeaway });
        _list.Reload();

        await _list.ResumeCommand.ExecuteAsync(_list.Rows.Single());

        await _navigation.Received(1).NavigateToPageAsync<OrderBuilderViewModel>(
            Arg.Is<object?>(p => p is OrderBuilderContext && ((OrderBuilderContext)p).DraftId == id && ((OrderBuilderContext)p).OrderType == OrderType.Takeaway));

        await _list.DiscardCommand.ExecuteAsync(_list.Rows.Single());
        _list.Rows.Should().BeEmpty();
        _store.List(Waiter).Should().BeEmpty();
    }
}
