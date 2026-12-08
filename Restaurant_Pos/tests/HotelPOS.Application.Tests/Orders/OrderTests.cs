using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Menu.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Orders;

public class OrderTests : DatabaseTestBase
{
    public OrderTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task Create_SnapshotsPriceAndTax_SoLaterMenuChangesDoNotAlterTheOrder()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var order = await CreateAsync(s, submit: true, Line(s.Biryani, 2, s.Spicy));

        await ChangePriceAsync(s.Biryani, 999m);
        var reloaded = await SendAsync(new GetOrderQuery(order.Id));

        var item = reloaded.Value.Items.Single();
        item.UnitPrice.Should().Be(260m);
        item.TaxRatePercent.Should().Be(5m);
        item.Modifiers.Should().ContainSingle().Which.Name.Should().Be("Spicy");
        reloaded.Value.ApproxSubtotal.Should().Be(520m);
        reloaded.Value.OrderNumber.Should().BeGreaterThanOrEqualTo(1001);
    }

    [Fact]
    public async Task Create_RejectsSoldOutItems_AndEnforcesModifierRules()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        await SendAsAdminAsync(new SetMenuItemAvailabilityCommand(s.Naan, new SetAvailabilityRequest { IsAvailable = false }));

        var soldOut = await TryCreateAsync(s, submit: false, Line(s.Naan, 1));
        var missingSpice = await TryCreateAsync(s, submit: false, Line(s.Biryani, 1));
        var foreignOption = await TryCreateAsync(s, submit: false, Line(s.Biryani, 1, s.Spicy, s.ExtraRaita + 1000));

        soldOut.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        missingSpice.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        missingSpice.Error.Message.Should().Contain("Spice level");
        foreignOption.Error!.Code.Should().Be(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Create_AllowsOrderingItem_WhenPreExistingLinkedModifierGroupHasNoActiveOptions()
    {
        var s = await SetupAsync();
        var emptyGroup = await SendAsAdminAsync(new CreateModifierGroupCommand(new SaveModifierGroupRequest { Name = "Table A", MinSelections = 1, MaxSelections = 4 }));
        await QueryAsync(async db =>
        {
            db.MenuItemModifierGroups.Add(new Domain.Menu.MenuItemModifierGroup { MenuItemId = s.Naan, ModifierGroupId = emptyGroup.Value.Id, SortOrder = 1 });
            return await db.SaveChangesAsync();
        });
        await AsWaiterAsync(s.WaiterA);

        var menu = (await SendAsync(new GetMenuQuery(null))).Value;
        menu.Items.Single(i => i.Id == s.Naan).ModifierGroupIds.Should().BeEmpty();

        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));
        order.Items.Should().ContainSingle().Which.ItemName.Should().Be("Butter Naan");
    }

    [Fact]
    public async Task Create_SetsTableStatus_AndASecondOrderOnTheTableIsRefusedWithTheExistingOne()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var first = await CreateAsync(s, submit: false, Line(s.Naan, 2));
        (await TableAsync(s.TableId)).Status.Should().Be(TableStatus.Ordering);

        await AsWaiterAsync(s.WaiterB);
        var second = await TryCreateAsync(s, submit: false, Line(s.Naan, 1));

        second.Error!.Code.Should().Be(ErrorCodes.TableNotAvailable);
        second.Error.Data.Should().BeOfType<OrderSummaryDto>().Which.Id.Should().Be(first.Id);
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task Submit_OfAnEmptyDraft_IsRefused_AndSubmittingMovesTheTableToPreparing()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var draft = await CreateAsync(s, submit: false);

        var empty = await SendAsync(new SubmitOrderCommand(draft.Id));
        empty.Error!.Code.Should().Be(ErrorCodes.BusinessRule);

        var replaced = await SendAsync(new ReplaceOrderItemsCommand(draft.Id, new ReplaceOrderItemsRequest
        {
            Items = new[] { Line(s.Naan, 3) },
            RowVersion = draft.RowVersion,
        }));
        var submitted = await SendAsync(new SubmitOrderCommand(draft.Id));

        replaced.IsSuccess.Should().BeTrue(replaced.Error?.Message);
        submitted.Value.Status.Should().Be(OrderStatus.Submitted);
        (await TableAsync(s.TableId)).Status.Should().Be(TableStatus.Preparing);
        Realtime.Events.Should().Contain(e => e.EventName == HubEvents.OrderCreated);
        Realtime.Events.Where(e => e.EventName == HubEvents.TableStatusChanged)
            .Select(e => ((TableStatusChangedEvent)e.Payload).Status)
            .Should().Equal(TableStatus.Ordering, TableStatus.Preparing);
    }

    [Fact]
    public async Task ConcurrentSubmits_OneSucceeds_TheOtherConflicts()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var draft = await CreateAsync(s, submit: false, Line(s.Naan, 1));

        var results = await Task.WhenAll(
            SendAsync(new SubmitOrderCommand(draft.Id)),
            SendAsync(new SubmitOrderCommand(draft.Id)));

        results.Count(r => r.IsSuccess).Should().Be(1);
        results.Single(r => r.IsFailure).Error!.Code.Should().BeOneOf(ErrorCodes.ConcurrencyConflict, ErrorCodes.InvalidStateTransition);
        Realtime.Events.Count(e => e.EventName == HubEvents.OrderCreated).Should().Be(1);
    }

    [Fact]
    public async Task CreateOrder_RepeatedWithTheSameRequestKey_ReturnsTheExistingOrder_NotASecondOne()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var key = Guid.NewGuid();
        var request = new CreateOrderRequest { OrderType = OrderType.Takeaway, GuestCount = 1, Items = new[] { Line(s.Naan, 1) }, Submit = true };

        // The first attempt committed but its answer was lost (client timeout during COMMIT); the retry carries the same key.
        var first = await SendAsync(new CreateOrderCommand(request, key));
        var again = await SendAsync(new CreateOrderCommand(request, key));
        var different = await SendAsync(new CreateOrderCommand(request, Guid.NewGuid()));

        first.IsSuccess.Should().BeTrue(first.Error?.Message);
        again.IsSuccess.Should().BeTrue(again.Error?.Message);
        again.Value.Id.Should().Be(first.Value.Id);
        different.Value.Id.Should().NotBe(first.Value.Id);
        (await QueryAsync(db => db.Orders.CountAsync(o => o.IdempotencyKey == key))).Should().Be(1);
        Realtime.Events.Count(e => e.EventName == HubEvents.OrderCreated).Should().Be(2);
    }

    [Fact]
    public async Task AppendItems_RepeatedWithTheSameRequestKey_DoesNotSendASecondBatch()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));
        var key = Guid.NewGuid();
        var request = new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } };

        var first = await SendAsync(new AppendOrderItemsCommand(order.Id, request, key));
        var again = await SendAsync(new AppendOrderItemsCommand(order.Id, request, key));
        var next = await SendAsync(new AppendOrderItemsCommand(order.Id, request, Guid.NewGuid()));

        first.IsSuccess.Should().BeTrue(first.Error?.Message);
        again.IsSuccess.Should().BeTrue(again.Error?.Message);
        again.Value.Items.Select(i => i.BatchNumber).Should().Equal(1, 2);
        next.Value.Items.Select(i => i.BatchNumber).Should().Equal(1, 2, 3);
    }

    // ORD-001: A commits, B commits, A is retried (lost response, restart, expired middleware record): A must not run twice.
    [Fact]
    public async Task AppendRetriedAfterALaterAppendCommitted_DoesNotCreateAThirdBatch_OrTakeStockOrKotTwice()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var track = await SendAsAdminAsync(new SetMenuItemStockCommand(s.Naan, new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = 20 }));
        track.IsSuccess.Should().BeTrue(track.Error?.Message);
        await AsWaiterAsync(s.WaiterA);
        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));
        var (keyA, keyB) = (Guid.NewGuid(), Guid.NewGuid());

        (await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, keyA))).IsSuccess.Should().BeTrue();
        (await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 3) } }, keyB))).IsSuccess.Should().BeTrue();
        Realtime.Reset();
        var retryA = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, keyA));

        retryA.IsSuccess.Should().BeTrue(retryA.Error?.Message);
        retryA.Value.Items.Select(i => i.BatchNumber).Should().Equal(1, 2, 3);
        (await QueryAsync(db => db.KitchenOrders.CountAsync(k => k.OrderId == order.Id))).Should().Be(3, "one ticket per committed batch");
        (await QueryAsync(db => db.MenuItems.Where(m => m.Id == s.Naan).Select(m => m.StockRemaining).SingleAsync())).Should().Be(14, "20 - 1 - 2 - 3, the retry took nothing");
        Realtime.Events.Should().NotContain(e => e.EventName == HubEvents.KitchenTicketCreated);
    }

    // RT-001: "did my request succeed?" — the answer a client needs after a lost response.
    [Fact]
    public async Task LookupByKey_ReturnsTheOrderCreatedOrAppendedWithThatKey_AndNotFoundForAnUnknownKey()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var (createKey, appendKey) = (Guid.NewGuid(), Guid.NewGuid());
        var created = await SendAsync(new CreateOrderCommand(
            new CreateOrderRequest { TableId = s.TableId, GuestCount = 2, Items = new[] { Line(s.Naan, 1) }, Submit = true }, createKey));
        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        (await SendAsync(new AppendOrderItemsCommand(created.Value.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, appendKey))).IsSuccess.Should().BeTrue();

        var byCreate = await SendAsync(new GetOrderByKeyQuery(createKey));
        var byAppend = await SendAsync(new GetOrderByKeyQuery(appendKey));
        var unknown = await SendAsync(new GetOrderByKeyQuery(Guid.NewGuid()));

        byCreate.Value.Id.Should().Be(created.Value.Id);
        byAppend.Value.Id.Should().Be(created.Value.Id);
        byAppend.Value.Items.Should().HaveCount(2);
        unknown.IsFailure.Should().BeTrue();
        unknown.Error!.Code.Should().Be(ErrorCodes.NotFound);

        await AsWaiterAsync(s.WaiterB);
        var other = await SendAsync(new GetOrderByKeyQuery(createKey));
        other.IsFailure.Should().BeTrue("another waiter's order is not handed out by key");
    }

    [Fact]
    public async Task AppendKey_ReusedOnAnotherOrder_IsRefused_AndAppendsNothing()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var first = await CreateAsync(s, submit: true, Line(s.Naan, 1));
        var key = Guid.NewGuid();
        (await SendAsync(new AppendOrderItemsCommand(first.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, key))).IsSuccess.Should().BeTrue();
        await SendAsync(new CancelOrderCommand(first.Id, new CancelOrderRequest { Reason = "Guests left" }));
        var second = await CreateAsync(s, submit: true, Line(s.Naan, 1));

        var reused = await SendAsync(new AppendOrderItemsCommand(second.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }, key));

        reused.IsFailure.Should().BeTrue();
        reused.Error!.Code.Should().Be(ErrorCodes.Duplicate);
        (await QueryAsync(db => db.OrderItems.CountAsync(i => i.OrderId == second.Id))).Should().Be(1);
    }

    [Fact]
    public async Task Append_CreatesTheNextBatch_ButNotOnceABillWasRequested()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));

        var appended = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, Guid.NewGuid()));
        await QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Orders\" SET \"Status\" = {(int)OrderStatus.BillRequested} WHERE \"Id\" = {order.Id}"));
        var locked = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }));

        appended.Value.Items.Select(i => i.BatchNumber).Should().Equal(1, 2);
        appended.Value.Items.Should().OnlyContain(i => i.Status == OrderItemStatus.Sent);
        locked.Error!.Code.Should().Be(ErrorCodes.WithdrawBillFirst);
    }

    [Fact]
    public async Task Waiters_CannotChangeAnotherWaitersOrder_ButAManagerCan()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));

        await AsWaiterAsync(s.WaiterB);
        var byOtherWaiter = await SendAsync(new CancelOrderCommand(order.Id, new CancelOrderRequest()));
        var appendByOther = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 1) } }));

        CurrentUser.SignIn(s.Manager, "manager", Roles.Manager);
        var byManager = await SendAsync(new CancelOrderCommand(order.Id, new CancelOrderRequest { Reason = "Wrong table" }));

        byOtherWaiter.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        appendByOther.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        byManager.Value.Status.Should().Be(OrderStatus.Cancelled);
        (await QueryAsync(db => db.AuditLogs.AnyAsync(a => a.Action == "Order.Cancelled" && a.UserId == s.Manager))).Should().BeTrue();
    }

    [Fact]
    public async Task AppendItems_WithPerItemOrderType_CreatesSequentialKotAndUpdatesTotals()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));
        order.ApproxSubtotal.Should().Be(50m);
        order.Tickets.Select(t => t.TicketNumber).Should().Equal($"{order.OrderNumber}-1");

        var secondBatch = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest
        {
            Items = new[]
            {
                new OrderItemInput { MenuItemId = s.Naan, Quantity = 2, OrderType = "dine_in" },
                new OrderItemInput { MenuItemId = s.Biryani, Quantity = 1, ModifierOptionIds = new[] { s.Spicy }, OrderType = "parcel" },
            },
        }, Guid.NewGuid()));

        secondBatch.IsSuccess.Should().BeTrue(secondBatch.Error?.Message);
        secondBatch.Value.ApproxSubtotal.Should().Be(50m + 100m + 260m);
        secondBatch.Value.Tickets.Select(t => t.TicketNumber).Should().Equal($"{order.OrderNumber}-1", $"{order.OrderNumber}-2");
        secondBatch.Value.Items.Where(i => i.BatchNumber == 2).Select(i => (i.ItemName, i.IsParcel))
            .Should().Equal(("Butter Naan", false), ("Chicken Biryani (Parcel)", true));

        var batch2TicketId = secondBatch.Value.Tickets[1].Id;
        var batch2TicketItems = await QueryAsync(db => db.KitchenOrders.AsNoTracking()
            .Where(k => k.Id == batch2TicketId)
            .SelectMany(k => k.Items)
            .OrderBy(ki => ki.OrderItemId)
            .Select(ki => new { ki.OrderItem!.BatchNumber, ki.OrderItem.ItemName, ki.OrderItem.IsParcel })
            .ToListAsync());
        batch2TicketItems.Select(i => (i.BatchNumber, i.ItemName, i.IsParcel))
            .Should().Equal((2, "Butter Naan", false), (2, "Chicken Biryani (Parcel)", true));

        var thirdBatch = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = s.Naan, Quantity = 1, OrderType = "parcel" } },
        }, Guid.NewGuid()));

        thirdBatch.IsSuccess.Should().BeTrue(thirdBatch.Error?.Message);
        thirdBatch.Value.ApproxSubtotal.Should().Be(460m);
        thirdBatch.Value.Tickets.Select(t => t.TicketNumber).Should().Equal($"{order.OrderNumber}-1", $"{order.OrderNumber}-2", $"{order.OrderNumber}-3");
    }

    [Fact]
    public async Task PreparingOrders_CanBeCancelledOnlyByAManagerWithAReason()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));
        await QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Orders\" SET \"Status\" = {(int)OrderStatus.Preparing} WHERE \"Id\" = {order.Id}"));

        var byWaiter = await SendAsync(new CancelOrderCommand(order.Id, new CancelOrderRequest { Reason = "Too slow" }));
        CurrentUser.SignIn(s.Manager, "manager", Roles.Manager);
        var withoutReason = await SendAsync(new CancelOrderCommand(order.Id, new CancelOrderRequest()));
        var withReason = await SendAsync(new CancelOrderCommand(order.Id, new CancelOrderRequest { Reason = "Guest allergy" }));

        byWaiter.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        withoutReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        withReason.Value.CancelReason.Should().Be("Guest allergy");
    }

    // Was "Cancel_LeavesGuestsSeated_WhenTheTableWasOccupiedBeforeTheOrder": a keypad Occupy on a table with chairs now seats the party
    // as its own empty order that the first order takes over (FLR-002), so cancelling that order sends the party away and frees the
    // table. The old "occupied without an order" state only remains on a table with no chairs at all.
    [Fact]
    public async Task Cancel_AfterAKeypadOccupy_FreesThePartysChairsAndTheTable()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);
        var table = await TableAsync(s.TableId);
        await SendAsync(new OccupyTableCommand(s.TableId, new OccupyTableRequest
        {
            GuestCount = 2,
            RowVersion = Common.RowVersions.Encode(table.RowVersion),
        }));
        var order = await CreateAsync(s, submit: true, Line(s.Naan, 1));

        await SendAsync(new CancelOrderCommand(order.Id, new CancelOrderRequest()));

        var after = await TableAsync(s.TableId);
        after.Status.Should().Be(TableStatus.Available);
        after.CurrentOrderId.Should().BeNull();
        after.GuestCount.Should().BeNull();
        after.OccupiedAt.Should().BeNull();
    }

    [Fact]
    public async Task IdempotencyStore_ReplaysTheStoredResponse_AndRejectsAReusedKey()
    {
        var store = Fixture.Services.GetRequiredService<IIdempotencyStore>();
        var key = Guid.NewGuid();

        var first = await store.BeginAsync(key, 7, "POST /api/orders", "hash-a");
        var whileRunning = await store.BeginAsync(key, 7, "POST /api/orders", "hash-a");
        await store.CompleteAsync(key, 201, "{\"success\":true}");
        var replay = await store.BeginAsync(key, 7, "POST /api/orders", "hash-a");
        var otherPayload = await store.BeginAsync(key, 7, "POST /api/orders", "hash-b");
        var otherUser = await store.BeginAsync(key, 8, "POST /api/orders", "hash-a");

        first.Outcome.Should().Be(IdempotencyOutcome.Started);
        whileRunning.Outcome.Should().Be(IdempotencyOutcome.InProgress);
        replay.Should().Be(new IdempotencyBegin(IdempotencyOutcome.Replay, 201, "{\"success\":true}"));
        otherPayload.Outcome.Should().Be(IdempotencyOutcome.KeyReused);
        otherUser.Outcome.Should().Be(IdempotencyOutcome.KeyReused);
    }

    [Fact]
    public async Task IdempotencyStore_LetsARetryTakeOverAKeyAbandonedByACrashedRequest()
    {
        var store = Fixture.Services.GetRequiredService<IIdempotencyStore>();
        var key = Guid.NewGuid();
        await store.BeginAsync(key, 7, "POST /api/orders", "hash-a");

        Clock.Advance(TimeSpan.FromMinutes(3));
        var retry = await store.BeginAsync(key, 7, "POST /api/orders", "hash-a");

        retry.Outcome.Should().Be(IdempotencyOutcome.Started);
    }

    [Fact]
    public async Task Create_TakeawayOrder_WithoutTable_Succeeds_AndLabelsWithOrderNumber()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);

        var result = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway,
            TableId = null,
            GuestCount = 1,
            Submit = true,
            Items = new[] { Line(s.Biryani, 1, s.Spicy) },
        }));

        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        var order = result.Value;
        order.OrderType.Should().Be(OrderType.Takeaway);
        order.TableId.Should().BeNull();
        order.TableCode.Should().Be($"TA-{order.OrderNumber}");

        // Table on floor remains untouched
        var table = await TableAsync(s.TableId);
        table.CurrentOrderId.Should().BeNull();
        table.Status.Should().Be(TableStatus.Available);

        // Tickets carry synthetic label
        var tickets = await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == order.Id).ToListAsync());
        tickets.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Create_TakeawayWithTable_OrDineInWithoutTable_FailsValidation()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);

        var takeawayWithTable = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway,
            TableId = s.TableId,
            GuestCount = 1,
            Items = new[] { Line(s.Biryani, 1, s.Spicy) },
        }));

        var dineInWithoutTable = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.DineIn,
            TableId = null,
            GuestCount = 2,
            Items = new[] { Line(s.Biryani, 1, s.Spicy) },
        }));

        takeawayWithTable.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        takeawayWithTable.Error.Details.Should().Contain(d => string.Equals(d.Field, "TableId", StringComparison.OrdinalIgnoreCase) && d.Message.Contains("Takeaway and delivery orders must not specify a table"));

        dineInWithoutTable.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        dineInWithoutTable.Error.Details.Should().Contain(d => string.Equals(d.Field, "TableId", StringComparison.OrdinalIgnoreCase) && d.Message.Contains("Select a table"));
    }

    [Fact]
    public async Task Create_DeliveryOrder_ValidatesCustomerInfo_AndSetsSyntheticLabel()
    {
        var s = await SetupAsync();
        await AsWaiterAsync(s.WaiterA);

        var missingCustomer = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Delivery,
            TableId = null,
            GuestCount = 1,
            Items = new[] { Line(s.Biryani, 1, s.Spicy) },
        }));

        missingCustomer.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        missingCustomer.Error.Details.Should().Contain(d => string.Equals(d.Field, "CustomerName", StringComparison.OrdinalIgnoreCase) && d.Message.Contains("Customer name is required"));

        var validDelivery = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Delivery,
            TableId = null,
            CustomerName = "Arun",
            CustomerPhone = "9876543210",
            DeliveryAddress = "42 Ocean Drive, Chennai",
            DeliveryNotes = "Leave at gate",
            GuestCount = 1,
            Submit = true,
            Items = new[] { Line(s.Biryani, 1, s.Spicy) },
        }));

        validDelivery.IsSuccess.Should().BeTrue(validDelivery.Error?.Message);
        var order = validDelivery.Value;
        order.OrderType.Should().Be(OrderType.Delivery);
        order.TableId.Should().BeNull();
        order.TableCode.Should().Be($"DL-{order.OrderNumber}");
        order.CustomerName.Should().Be("Arun");
        order.CustomerPhone.Should().Be("9876543210");
        order.DeliveryAddress.Should().Be("42 Ocean Drive, Chennai");
        order.DeliveryNotes.Should().Be("Leave at gate");

        // UAT-03: adding food keeps the customer (the append carries none) and stays the same delivery.
        var appended = await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Naan, 2) } }, Guid.NewGuid()));
        appended.IsSuccess.Should().BeTrue(appended.Error?.Message);
        (appended.Value.Id, appended.Value.OrderType, appended.Value.CustomerName, appended.Value.DeliveryAddress).Should().Be((order.Id, OrderType.Delivery, "Arun", "42 Ocean Drive, Chennai"));

        // Edit details: the waiter may change the customer until the order is billed; blanks are refused; another waiter may not.
        var edited = await SendAsync(new UpdateDeliveryDetailsCommand(order.Id, new UpdateDeliveryDetailsRequest
        {
            CustomerName = "Arun K", CustomerPhone = "9876500000", DeliveryAddress = "44 Ocean Drive, Chennai", DeliveryNotes = null,
        }));
        edited.IsSuccess.Should().BeTrue(edited.Error?.Message);
        (edited.Value.CustomerName, edited.Value.CustomerPhone, edited.Value.DeliveryAddress, edited.Value.DeliveryNotes)
            .Should().Be(("Arun K", "9876500000", "44 Ocean Drive, Chennai", (string?)null));
        (await SendAsync(new UpdateDeliveryDetailsCommand(order.Id, new UpdateDeliveryDetailsRequest { CustomerName = "Arun", CustomerPhone = "", DeliveryAddress = "x" })))
            .Error!.Code.Should().Be(ErrorCodes.ValidationError);
        await AsWaiterAsync(s.WaiterB);
        (await SendAsync(new UpdateDeliveryDetailsCommand(order.Id, new UpdateDeliveryDetailsRequest { CustomerName = "X", CustomerPhone = "1", DeliveryAddress = "Y" })))
            .Error!.Code.Should().Be(ErrorCodes.Forbidden);
    }

    private sealed record Setup(int TableId, int Naan, int Biryani, int Spicy, int ExtraRaita, int WaiterA, int WaiterB, int Manager);

    private async Task<Setup> SetupAsync()
    {
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
        var section = await SendAsync(new CreateSectionCommand(new CreateSectionRequest { Name = "Ground Floor", SortOrder = 1 }));
        var table = await SendAsync(new CreateTableCommand(new CreateTableRequest { Code = "T05", SectionId = section.Value.Id, Capacity = 4 }));
        var category = await SendAsync(new CreateCategoryCommand(new CreateCategoryRequest { Name = "Mains", SortOrder = 1 }));
        var tax = await SendAsync(new CreateTaxCommand(new SaveTaxRequest { Name = "GST 5%", Code = "GST5", RatePercent = 5m }));
        var spice = await SendAsync(new CreateModifierGroupCommand(new SaveModifierGroupRequest { Name = "Spice level", MinSelections = 1, MaxSelections = 1 }));
        spice = await SendAsync(new AddModifierOptionCommand(spice.Value.Id, new SaveModifierOptionRequest { Name = "Spicy", SortOrder = 1 }));
        var addOns = await SendAsync(new CreateModifierGroupCommand(new SaveModifierGroupRequest { Name = "Add-ons", MinSelections = 0, MaxSelections = 2 }));
        addOns = await SendAsync(new AddModifierOptionCommand(addOns.Value.Id, new SaveModifierOptionRequest { Name = "Extra raita", PriceDelta = 30m, SortOrder = 1 }));
        var station = await QueryAsync(db => db.PreparationStations.Select(p => p.Id).FirstAsync());

        MenuItemDto Created(Result<MenuItemDto> r)
        {
            r.IsSuccess.Should().BeTrue(r.Error?.Message);
            return r.Value;
        }

        var naan = Created(await SendAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
        {
            CategoryId = category.Value.Id, Name = "Butter Naan", Price = 50m, TaxId = tax.Value.Id, PreparationStationId = station,
        })));
        var biryani = Created(await SendAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
        {
            CategoryId = category.Value.Id, Name = "Chicken Biryani", Price = 260m, TaxId = tax.Value.Id, PreparationStationId = station,
            ModifierGroupIds = new[] { spice.Value.Id, addOns.Value.Id },
        })));

        var waiterA = await CreateUserAsync("waitera", "secret1", Roles.Waiter);
        var waiterB = await CreateUserAsync("waiterb", "secret1", Roles.Waiter);
        var manager = await CreateUserAsync("managerx", "secret1", Roles.Manager);
        Realtime.Reset();
        return new Setup(table.Value.Id, naan.Id, biryani.Id, spice.Value.Options.Single().Id, addOns.Value.Options.Single().Id, waiterA.Id, waiterB.Id, manager.Id);
    }

    private Task AsWaiterAsync(int userId)
    {
        CurrentUser.SignIn(userId, "waiter" + userId, Roles.Waiter);
        return Task.CompletedTask;
    }

    private static OrderItemInput Line(int menuItemId, int quantity, params int[] options) =>
        new() { MenuItemId = menuItemId, Quantity = quantity, ModifierOptionIds = options };

    private Task<Result<OrderDetailDto>> TryCreateAsync(Setup s, bool submit, params OrderItemInput[] items) =>
        SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = s.TableId, GuestCount = 2, Items = items, Submit = submit }));

    private async Task<OrderDetailDto> CreateAsync(Setup s, bool submit, params OrderItemInput[] items)
    {
        var result = await TryCreateAsync(s, submit, items);
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    private async Task ChangePriceAsync(int menuItemId, decimal price)
    {
        var item = (await SendAsAdminAsync(new GetMenuItemQuery(menuItemId))).Value;
        var result = await SendAsAdminAsync(new UpdateMenuItemCommand(menuItemId, new UpdateMenuItemRequest
        {
            CategoryId = item.CategoryId,
            Name = item.Name,
            Price = price,
            TaxId = item.TaxId,
            PreparationStationId = item.PreparationStationId,
            ModifierGroupIds = item.ModifierGroupIds,
            RowVersion = item.RowVersion,
        }));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
    }

    private Task<Domain.Floor.Table> TableAsync(int id) => QueryAsync(db => db.Tables.AsNoTracking().SingleAsync(t => t.Id == id));
}
