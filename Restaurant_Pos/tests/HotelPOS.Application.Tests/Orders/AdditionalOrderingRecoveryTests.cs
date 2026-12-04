using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Billing.Queries;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Orders;

// FPG-KITCHEN: additional ordering and recovery. One customer orders Idli and Dosa, then more Dosas, then Coffee: every batch stays on the same
// order and bill with its own KOT; a retried request (lost response, restart, old key after a newer append) never repeats a KOT, a stock
// deduction, an order line or an invoice; and additional orders behave by financial state (before the bill, after the bill request, after
// part payment, after full settlement). Every request here is sent in a fresh scope with its own DbContext, exactly like a new process
// after a restart: the only memory a retry can lean on is the database (OrderBatchKeys / Order.IdempotencyKey).
public class AdditionalOrderingRecoveryTests : CashTestBase
{
    protected override bool OpensCounterShifts => true;

    public AdditionalOrderingRecoveryTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private sealed record Menu(int Idli, int Dosa, int Coffee);

    private async Task<int> ItemAsync(string name, decimal price, int? stock)
    {
        var categoryId = await QueryAsync(db => db.Categories.Select(c => c.Id).FirstAsync());
        var taxId = await QueryAsync(db => db.Taxes.Select(t => t.Id).FirstAsync());
        var station = await QueryAsync(db => db.PreparationStations.Where(p => p.Code == "MAIN").Select(p => p.Id).FirstAsync());
        var created = await SendAsAdminAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
        {
            CategoryId = categoryId, Name = name, Price = price, TaxId = taxId, PreparationStationId = station,
        }));
        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        if (stock is { } quantity)
        {
            (await SendAsAdminAsync(new SetMenuItemStockCommand(created.Value.Id, new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = quantity }))).IsSuccess.Should().BeTrue();
        }

        return created.Value.Id;
    }

    private async Task<(Venue V, Menu M)> SetupAsync(int tables = 2)
    {
        var v = await VenueAsync(tables);
        var menu = new Menu(await ItemAsync("Idli", 40m, 50), await ItemAsync("Dosa", 60m, 50), await ItemAsync("Coffee", 30m, 50));
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        Realtime.Reset();
        return (v, menu);
    }

    private static OrderItemInput Line(int menuItemId, int quantity) => new() { MenuItemId = menuItemId, Quantity = quantity };

    private static AppendOrderItemsRequest Add(params OrderItemInput[] items) => new() { Items = items };

    private Task<int> StockAsync(int menuItemId) =>
        QueryAsync(db => db.MenuItems.Where(m => m.Id == menuItemId).Select(m => m.StockRemaining!.Value).SingleAsync());

    private Task<int> TicketCountAsync(int orderId) => QueryAsync(db => db.KitchenOrders.CountAsync(k => k.OrderId == orderId));

    private Task<OrderStatus> OrderStatusAsync(int orderId) =>
        QueryAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync());

    private async Task<OrderDetailDto> CreateAsync(Venue v, int tableId, Guid? key, params OrderItemInput[] items)
    {
        var created = await SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = tableId, GuestCount = 2, Items = items, Submit = true }, key));
        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        return created.Value;
    }

    private async Task CookAndPickupAllAsync(Venue v, int orderId)
    {
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var open = (await SendAsync(new GetOrderQuery(orderId))).Value.Tickets.Where(t => t.Status != KitchenOrderStatus.Completed && t.Status != KitchenOrderStatus.Cancelled).ToList();
        foreach (var ticket in open)
        {
            if (ticket.Status == KitchenOrderStatus.New)
            {
                (await SendAsync(new AcceptKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
            }

            if (ticket.Status != KitchenOrderStatus.Ready)
            {
                (await SendAsync(new MarkKitchenTicketReadyCommand(ticket.Id))).IsSuccess.Should().BeTrue();
            }
        }

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        foreach (var ticket in open)
        {
            (await SendAsync(new CompleteKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        }
    }

    private async Task<BillDetailDto> PayAsync(Venue v, BillDetailDto bill, decimal? amount = null)
    {
        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, amount ?? bill.GrandTotal, amount ?? bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        return paid.Value;
    }

    // ---- one customer: Idli + Dosa, more Dosas, then Coffee ----

    [Fact]
    public async Task IdliAndDosa_ThenMoreDosas_ThenCoffee_StayOnOneOrderAndOneBill_WithOneKotBatchEach()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Idli, 2), Line(m.Dosa, 1));
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 2)), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), Guid.NewGuid()))).IsSuccess.Should().BeTrue();

        var current = (await SendAsync(new GetOrderQuery(order.Id))).Value;
        current.Items.Select(i => (i.BatchNumber, i.ItemName, i.Quantity)).Should().Equal((1, "Idli", 2), (1, "Dosa", 1), (2, "Dosa", 2), (3, "Coffee", 1));
        current.Tickets.OrderBy(t => t.BatchNumber).Select(t => t.BatchNumber).Should().Equal(new[] { 1, 2, 3 }, "one KOT batch per send");
        current.Tickets.Select(t => t.TicketNumber).Distinct().Should().HaveCount(3);
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(1, "all batches are the same customer's order");
        (await StockAsync(m.Idli), await StockAsync(m.Dosa), await StockAsync(m.Coffee)).Should().Be((48, 47, 49));

        await CookAndPickupAllAsync(v, order.Id);
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;

        bill.Items.Select(i => i.Quantity).Sum().Should().Be(6);
        bill.Subtotal.Should().Be(2 * 40m + 3 * 60m + 30m);
        (await QueryAsync(db => db.Bills.CountAsync(b => b.OrderId == order.Id))).Should().Be(1, "one order, one bill");
    }

    // ---- recovery: a retried append never repeats anything ----

    [Fact]
    public async Task AppendCommitted_ThenTheBillIsRequested_ARetryOfTheSameKeyAnswersTheOrder_AndAddsNothing()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Idli, 1));
        var key = Guid.NewGuid();
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 2)), key))).IsSuccess.Should().BeTrue();
        await CookAndPickupAllAsync(v, order.Id);
        (await SendAsync(new RequestBillCommand(order.Id))).IsSuccess.Should().BeTrue();
        Realtime.Reset();

        // The response of the append was lost; the waiter's phone retries after the bill was already requested.
        var retry = await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 2)), key));

        retry.IsSuccess.Should().BeTrue(retry.Error?.Message);
        retry.Value.Items.Where(i => i.Status != OrderItemStatus.Cancelled).Select(i => i.Quantity).Should().Equal(1, 2);
        (await TicketCountAsync(order.Id)).Should().Be(2);
        (await StockAsync(m.Dosa)).Should().Be(48, "taken once");
        Realtime.Events.Should().NotContain(e => e.EventName == HubEvents.KitchenTicketCreated);
    }

    [Fact]
    public async Task AppendCommitted_ThenTheOrderIsPaidAndPicked_ARetryOfTheOldKeyStillAnswersTheOrder_AndAddsNothing()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Idli, 1));
        var key = Guid.NewGuid();
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), key))).IsSuccess.Should().BeTrue();
        await CookAndPickupAllAsync(v, order.Id);
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        await PayAsync(v, bill);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Completed);

        var retry = await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), key));

        retry.IsSuccess.Should().BeTrue(retry.Error?.Message);
        (await TicketCountAsync(order.Id)).Should().Be(2);
        (await StockAsync(m.Coffee)).Should().Be(49);
        (await QueryAsync(db => db.Bills.CountAsync(b => b.OrderId == order.Id))).Should().Be(1);
    }

    // Restart mid-append: the transaction died before COMMIT (nothing persisted), then the retry with the same key must apply the batch once.
    [Fact]
    public async Task AppendThatNeverCommitted_ThenRetriedWithTheSameKey_AppliesOnce_AndAThirdRetryAddsNothing()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Idli, 1));
        var key = Guid.NewGuid();

        // A rejected attempt (the waiter lacked the edit rights) leaves no trace and must not burn the key.
        CurrentUser.SignIn(v.CashierA, "cashierA", Roles.Cashier);
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 2)), key))).IsFailure.Should().BeTrue();
        (await QueryAsync(db => db.OrderBatchKeys.CountAsync(k => k.IdempotencyKey == key))).Should().Be(0);
        (await StockAsync(m.Dosa)).Should().Be(50);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 2)), key))).IsSuccess.Should().BeTrue();
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 2)), key))).IsSuccess.Should().BeTrue();

        (await TicketCountAsync(order.Id)).Should().Be(2);
        (await StockAsync(m.Dosa)).Should().Be(48);
        (await QueryAsync(db => db.OrderItems.CountAsync(i => i.OrderId == order.Id))).Should().Be(2, "no duplicate order line");
        (await QueryAsync(db => db.OrderBatchKeys.CountAsync(k => k.IdempotencyKey == key))).Should().Be(1);
    }

    [Fact]
    public async Task CreateRetriedAfterRestart_WithTheSameKey_ReturnsTheSameOrder_WithOneKotAndOneStockDeduction()
    {
        var (v, m) = await SetupAsync();
        var key = Guid.NewGuid();
        var first = await CreateAsync(v, v.Tables[0], key, Line(m.Dosa, 3));

        var retry = await SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = v.Tables[0], GuestCount = 2, Items = new[] { Line(m.Dosa, 3) }, Submit = true }, key));

        retry.Value.Id.Should().Be(first.Id);
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(1);
        (await TicketCountAsync(first.Id)).Should().Be(1);
        (await StockAsync(m.Dosa)).Should().Be(47);
    }

    // ---- two waiters / two drafts for the same table group ----

    [Fact]
    public async Task TwoWaitersCreatingAtOnceForTheSameTable_ProduceOneOrder_OneKot_AndOneStockDeduction()
    {
        var (v, m) = await SetupAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var results = await Task.WhenAll(
            SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = v.Tables[0], GuestCount = 2, Items = new[] { Line(m.Dosa, 2) }, Submit = true }, Guid.NewGuid())),
            SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = v.Tables[0], GuestCount = 2, Items = new[] { Line(m.Dosa, 2) }, Submit = true }, Guid.NewGuid())));

        results.Count(r => r.IsSuccess).Should().Be(1, "the table has one party; the second request is refused, not duplicated");
        results.Single(r => r.IsFailure).Error!.Code.Should().BeOneOf(ErrorCodes.TableNotAvailable, ErrorCodes.ConcurrencyConflict, ErrorCodes.BusinessRule);
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(1);
        (await QueryAsync(db => db.KitchenOrders.CountAsync())).Should().Be(1);
        (await QueryAsync(db => db.OrderItems.CountAsync())).Should().Be(1);
        (await StockAsync(m.Dosa)).Should().Be(48);
    }

    [Fact]
    public async Task TwoSimultaneousAppendsFromTwoDevicesOfTheSameWaiter_BothLand_NoDuplicateKotOrStock()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Idli, 1));
        var (keyA, keyB) = (Guid.NewGuid(), Guid.NewGuid());

        var results = await Task.WhenAll(
            SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 1)), keyA)),
            SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), keyB)));
        // A retry of each, as a phone does when it did not hear back.
        var retries = await Task.WhenAll(
            SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Dosa, 1)), keyA)),
            SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), keyB)));

        results.Concat(retries).Should().OnlyContain(r => r.IsSuccess, "a conflict is retried by the pipeline and the retry is answered");
        (await TicketCountAsync(order.Id)).Should().Be(3);
        (await QueryAsync(db => db.OrderItems.Where(i => i.OrderId == order.Id).Select(i => i.BatchNumber).Distinct().CountAsync())).Should().Be(3);
        (await StockAsync(m.Dosa), await StockAsync(m.Coffee)).Should().Be((49, 49));
    }

    // ---- additional ordering by the order's financial state ----

    [Fact]
    public async Task AfterTheBillWasRequested_AppendIsRefusedUntilWithdrawn_ThenTheRebillIsTheOnlyLiveBill_WithOneInvoice()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Idli, 2));
        await CookAndPickupAllAsync(v, order.Id);
        var first = (await SendAsync(new RequestBillCommand(order.Id))).Value;

        var refused = await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), Guid.NewGuid()));
        refused.Error!.Code.Should().Be(ErrorCodes.WithdrawBillFirst);
        (await StockAsync(m.Coffee)).Should().Be(50, "a refused append takes no stock");
        (await TicketCountAsync(order.Id)).Should().Be(1);

        var version = (await SendAsync(new GetOrderQuery(order.Id))).Value.RowVersion;
        (await SendAsync(new WithdrawBillRequestCommand(order.Id, "Guests want coffee", version))).IsSuccess.Should().BeTrue();
        (await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        await CookAndPickupAllAsync(v, order.Id);
        var second = (await SendAsync(new RequestBillCommand(order.Id))).Value;

        second.Id.Should().NotBe(first.Id);
        second.Subtotal.Should().Be(2 * 40m + 30m);
        (await QueryAsync(db => db.Bills.Where(b => b.OrderId == order.Id && b.Status != BillStatus.Voided).CountAsync())).Should().Be(1);
        (await QueryAsync(db => db.Bills.Where(b => b.OrderId == order.Id && b.Status == BillStatus.Voided).CountAsync())).Should().Be(1);
        (await TicketCountAsync(order.Id)).Should().Be(2);
        (await StockAsync(m.Coffee)).Should().Be(49);
    }

    // After part payment the order takes no more lines: the extra Coffee is a supplemental order with its own KOT and its own bill, the paid
    // bill is untouched, and the parent completes only when both its money and its food are done.
    [Fact]
    public async Task AfterPartPayment_AppendIsRefused_AndASupplementalOrderGetsItsOwnKotAndBill()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Dosa, 2));
        await CookAndPickupAllAsync(v, order.Id);
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        var part = await PayAsync(v, bill, 50m);

        var refused = await SendAsync(new AppendOrderItemsCommand(order.Id, Add(Line(m.Coffee, 1)), Guid.NewGuid()));
        var key = Guid.NewGuid();
        var supplemental = await SendAsync(new CreateSupplementalOrderCommand(order.Id, Add(Line(m.Coffee, 1)), key));
        var again = await SendAsync(new CreateSupplementalOrderCommand(order.Id, Add(Line(m.Coffee, 1)), key));

        refused.Error!.Code.Should().Be(ErrorCodes.OrderPaid);
        supplemental.IsSuccess.Should().BeTrue(supplemental.Error?.Message);
        again.Value.Id.Should().Be(supplemental.Value.Id);
        (await QueryAsync(db => db.Orders.CountAsync(o => o.ParentOrderId == order.Id))).Should().Be(1);
        (await TicketCountAsync(supplemental.Value.Id)).Should().Be(1);
        (await TicketCountAsync(order.Id)).Should().Be(1, "the parent's KOTs are untouched");
        (await StockAsync(m.Coffee)).Should().Be(49);
        (await SendAsync(new GetBillQuery(bill.Id))).Value.PaidAmount.Should().Be(50m);
        part.PaymentStatus.Should().Be(PaymentStatus.PartiallyPaid);

        // The parent settles; the supplemental order is still its own order with its own bill.
        var rest = (await SendAsync(new GetBillQuery(bill.Id))).Value;
        await PayAsync(v, rest, rest.GrandTotal - 50m);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Completed);
        (await OrderStatusAsync(supplemental.Value.Id)).Should().Be(OrderStatus.Submitted);
    }

    // After full settlement while the first food is still on the pass: the supplemental order is a new order with its own KOT; the parent
    // stays Paid (not Completed) until ITS ticket is picked, whatever happens to the supplemental order.
    [Fact]
    public async Task AfterFullSettlement_WithFoodStillOnThePass_ASupplementalOrderIsSeparate_AndTheParentCompletesOnItsOwnPickup()
    {
        var (v, m) = await SetupAsync();
        var order = await CreateAsync(v, v.Tables[0], Guid.NewGuid(), Line(m.Dosa, 1));
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        await PayAsync(v, bill);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Paid, "paid, the dosa is not even cooked");

        var supplemental = await SendAsync(new CreateSupplementalOrderCommand(order.Id, Add(Line(m.Coffee, 2)), Guid.NewGuid()));
        supplemental.IsSuccess.Should().BeTrue(supplemental.Error?.Message);

        await CookAndPickupAllAsync(v, supplemental.Value.Id);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Paid, "the parent's own dosa is still outstanding");
        await CookAndPickupAllAsync(v, order.Id);

        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Completed);
        (await OrderStatusAsync(supplemental.Value.Id)).Should().NotBe(OrderStatus.Completed, "the supplemental order is not paid yet");
        var childBill = (await SendAsync(new RequestBillCommand(supplemental.Value.Id))).Value;
        childBill.Id.Should().NotBe(bill.Id);
        childBill.Subtotal.Should().Be(60m);
        (await QueryAsync(db => db.Bills.CountAsync(b => b.Status != BillStatus.Voided))).Should().Be(2, "one bill per order");
        (await StockAsync(m.Coffee), await StockAsync(m.Dosa)).Should().Be((48, 49));
    }
}
