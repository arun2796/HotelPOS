using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Orders;

// Client UAT 2026-12-09 (P0): a paid takeaway or delivery vanished from My Orders / Orders while the kitchen was still cooking it,
// because GET api/orders/active dropped every Paid order. An order now stays Active until it is paid AND every kitchen ticket has
// left the pass; its kitchen, fulfilment and payment states are separate fields derived from the tickets and the bills.
public class OperationalVisibilityTests : CashTestBase
{
    protected override bool OpensCounterShifts => true;

    public OperationalVisibilityTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task Takeaway_SentToTheKitchen_IsUnpaidAndNew_NotBillRequested()
    {
        var v = await VenueAsync();
        var orderId = await TakeawayAsync(v);

        var row = await ActiveRowAsync(orderId);
        row.Should().NotBeNull();
        row!.Status.Should().Be(OrderStatus.Submitted, "sending a takeaway to the kitchen no longer requests its bill");
        (row.KitchenStatus, row.FulfillmentState, row.PaymentState).Should().Be((KitchenOrderStatus.New, OrderFulfillmentState.Pending, OrderPaymentState.Unpaid));
        row.BillTotal.Should().BeNull();
        row.TicketCount.Should().Be(1);
    }

    [Fact]
    public async Task Takeaway_PaidBeforeTheKitchenStarts_StaysActive_UntilHandedOver_ThenMovesToHistory()
    {
        var v = await VenueAsync();
        var orderId = await TakeawayAsync(v);
        var bill = await RequestBillAsync(v, orderId);
        (await ActiveRowAsync(orderId))!.PaymentState.Should().Be(OrderPaymentState.BillRequested);

        await PayAsync(v, bill, bill.GrandTotal);

        var paid = await ActiveRowAsync(orderId);
        paid.Should().NotBeNull("a paid order whose food is not cooked yet is still being worked on");
        (paid!.Status, paid.PaymentState, paid.KitchenStatus, paid.FulfillmentState).Should().Be((OrderStatus.Paid, OrderPaymentState.Paid, KitchenOrderStatus.New, OrderFulfillmentState.Pending));
        paid.BalanceDue.Should().Be(0m);
        paid.BillTotal.Should().Be(bill.GrandTotal);
        (await HistoryAsync()).Should().NotContain(o => o.Id == orderId);

        var ticket = await OnlyTicketIdAsync(orderId);
        await CookAsync(v, ticket, KitchenOrderStatus.Preparing);
        (await ActiveRowAsync(orderId))!.KitchenStatus.Should().Be(KitchenOrderStatus.Preparing);
        await CookAsync(v, ticket, KitchenOrderStatus.Ready);
        var ready = await ActiveRowAsync(orderId);
        (ready!.KitchenStatus, ready.FulfillmentState, ready.ReadyTicketCount).Should().Be((KitchenOrderStatus.Ready, OrderFulfillmentState.AwaitingCollection, 1));

        await HandOverAsync(v, ticket);

        (await ActiveRowAsync(orderId)).Should().BeNull("paid and handed over: nothing is left to do");
        var done = (await HistoryAsync()).Single(o => o.Id == orderId);
        (done.Status, done.PaymentState, done.KitchenStatus, done.FulfillmentState).Should().Be((OrderStatus.Completed, OrderPaymentState.Paid, KitchenOrderStatus.Completed, OrderFulfillmentState.HandedOver));
        done.ClosedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task Delivery_PaidThenCookedThenHandedToTheRider_CompletesAndIsSearchableInHistory()
    {
        var v = await VenueAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var created = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Delivery,
            GuestCount = 1,
            Submit = true,
            CustomerName = "Meena Delivery",
            CustomerPhone = "9876500011",
            DeliveryAddress = "12 Gandhi Road",
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }));
        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        var orderId = created.Value.Id;
        var bill = await RequestBillAsync(v, orderId);
        await PayAsync(v, bill, bill.GrandTotal);
        (await ActiveRowAsync(orderId)).Should().NotBeNull();

        var ticket = await OnlyTicketIdAsync(orderId);
        await CookAsync(v, ticket, KitchenOrderStatus.Ready);
        (await ActiveRowAsync(orderId))!.FulfillmentState.Should().Be(OrderFulfillmentState.AwaitingCollection);
        await HandOverAsync(v, ticket);

        (await ActiveRowAsync(orderId)).Should().BeNull();
        var found = await HistoryAsync(search: "98765000");
        found.Should().ContainSingle(o => o.Id == orderId && o.Status == OrderStatus.Completed && o.CustomerName == "Meena Delivery");
        (await HistoryAsync(search: "meena")).Should().Contain(o => o.Id == orderId);
        (await HistoryAsync(search: "#" + created.Value.OrderNumber)).Should().Contain(o => o.Id == orderId);
    }

    [Fact]
    public async Task PartiallyPaid_FoodHandedOver_StaysActive_WithTheBalanceStillOwed()
    {
        var v = await VenueAsync();
        var orderId = await TakeawayAsync(v);
        var bill = await RequestBillAsync(v, orderId);
        var ticket = await OnlyTicketIdAsync(orderId);
        await CookAsync(v, ticket, KitchenOrderStatus.Ready);
        await HandOverAsync(v, ticket);

        AsCashierA(v);
        var part = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 100m, 100m), Guid.NewGuid()));
        part.IsSuccess.Should().BeTrue(part.Error?.Message);

        var row = await ActiveRowAsync(orderId);
        row.Should().NotBeNull("money is still owed");
        (row!.PaymentState, row.FulfillmentState, row.KitchenStatus).Should().Be((OrderPaymentState.PartiallyPaid, OrderFulfillmentState.HandedOver, KitchenOrderStatus.Completed));
        row.PaidAmount.Should().Be(100m);
        row.BalanceDue.Should().Be(bill.GrandTotal - 100m);
    }

    [Fact]
    public async Task SeveralKotBatches_PaidWhileOneBatchStillCooks_StaysActive_UntilTheLastBatchLeaves()
    {
        var v = await VenueAsync();
        var orderId = await TakeawayAsync(v);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var appended = await SendAsync(new AppendOrderItemsCommand(orderId, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 2 } },
        }));
        appended.IsSuccess.Should().BeTrue(appended.Error?.Message);
        var tickets = await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == orderId).OrderBy(k => k.BatchNumber).Select(k => k.Id).ToListAsync());
        tickets.Should().HaveCount(2);

        await CookAsync(v, tickets[0], KitchenOrderStatus.Ready);
        await HandOverAsync(v, tickets[0]);
        await CookAsync(v, tickets[1], KitchenOrderStatus.Preparing);
        var bill = await RequestBillAsync(v, orderId);
        await PayAsync(v, bill, bill.GrandTotal);

        var row = await ActiveRowAsync(orderId);
        row.Should().NotBeNull("the second batch is still cooking");
        (row!.PaymentState, row.KitchenStatus, row.OpenTicketCount, row.TicketCount).Should().Be((OrderPaymentState.Paid, KitchenOrderStatus.Preparing, 1, 2));

        await CookAsync(v, tickets[1], KitchenOrderStatus.Ready);
        await HandOverAsync(v, tickets[1]);
        (await ActiveRowAsync(orderId)).Should().BeNull();
        (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task ExplicitBillAndSend_BillExists_PaidWhileTheKitchenCooks_TicketsStayVisible()
    {
        var v = await VenueAsync();
        var orderId = await TakeawayAsync(v);
        var bill = await RequestBillAsync(v, orderId);
        (await ActiveRowAsync(orderId))!.Status.Should().Be(OrderStatus.BillRequested);

        await PayAsync(v, bill, bill.GrandTotal);

        var row = await ActiveRowAsync(orderId);
        (row!.PaymentState, row.OpenTicketCount, row.KitchenStatus).Should().Be((OrderPaymentState.Paid, 1, KitchenOrderStatus.New));
        var detail = await SendAsync(new GetOrderQuery(orderId));
        detail.Value.Tickets.Should().ContainSingle(t => t.Status == KitchenOrderStatus.New, "the paid order's ticket is still on record for the kitchen");
    }

    [Fact]
    public async Task History_IsScopedToTheWaiter_WhenMine_AndActiveScopeMatchesTheActiveEndpoint()
    {
        var v = await VenueAsync();
        var mine = await TakeawayAsync(v);
        var bill = await RequestBillAsync(v, mine);
        var ticket = await OnlyTicketIdAsync(mine);
        await CookAsync(v, ticket, KitchenOrderStatus.Ready);
        await HandOverAsync(v, ticket);
        await PayAsync(v, bill, bill.GrandTotal);
        var cashiersOwn = await TakeawayAsync(v, asCashier: true);
        var cashierBill = await RequestBillAsync(v, cashiersOwn);
        var cashierTicket = await OnlyTicketIdAsync(cashiersOwn);
        await CookAsync(v, cashierTicket, KitchenOrderStatus.Ready);
        await HandOverAsync(v, cashierTicket);
        await PayAsync(v, cashierBill, cashierBill.GrandTotal);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var waiterHistory = (await SendAsync(new ListOrdersQuery(new OrderQuery { Scope = OrderListScope.History, Mine = true }))).Value.Items;
        waiterHistory.Should().Contain(o => o.Id == mine).And.NotContain(o => o.Id == cashiersOwn);

        var active = (await SendAsync(new ListActiveOrdersQuery())).Value.Select(o => o.Id);
        var activeScope = (await SendAsync(new ListOrdersQuery(new OrderQuery { Scope = OrderListScope.Active, PageSize = 200 }))).Value.Items.Select(o => o.Id);
        activeScope.Should().BeEquivalentTo(active);
    }

    // Scenario I: the cashier's payment and the counter handover of the last ticket land at the same moment. Exactly one payment, one
    // settled bill, and the order closes (before the order lock, both could miss the close and leave it Paid forever).
    [Fact]
    public async Task PaymentAndLastHandover_AtTheSameMoment_CloseTheOrderOnce()
    {
        var v = await VenueAsync();
        for (var round = 0; round < 4; round++)
        {
            var orderId = await TakeawayAsync(v);
            var bill = await RequestBillAsync(v, orderId);
            var ticket = await OnlyTicketIdAsync(orderId);
            await CookAsync(v, ticket, KitchenOrderStatus.Ready);
            AsCashierA(v);

            var pay = SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));
            var hand = SendAsync(new HandoverKitchenTicketCommand(ticket, new HandoverRequest()));
            await Task.WhenAll(pay, hand);

            (await pay).IsSuccess.Should().BeTrue((await pay).Error?.Message);
            (await hand).IsSuccess.Should().BeTrue((await hand).Error?.Message);
            (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Completed, $"round {round}: paid and handed over");
            (await QueryAsync(db => db.Payments.CountAsync(p => p.BillId == bill.Id))).Should().Be(1);
            (await QueryAsync(db => db.Bills.CountAsync(b => b.OrderId == orderId && b.Status == BillStatus.Settled))).Should().Be(1);
            (await ActiveRowAsync(orderId)).Should().BeNull();
        }
    }

    // ---- helpers ----

    private async Task<int> TakeawayAsync(Venue v, bool asCashier = false)
    {
        if (asCashier)
        {
            AsCashierA(v);
        }
        else
        {
            CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
            CurrentUser.DeviceId = null;
        }

        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway,
            GuestCount = 1,
            Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value.Id;
    }

    private async Task<BillDetailDto> RequestBillAsync(Venue v, int orderId)
    {
        AsCashierA(v);
        var bill = await SendAsync(new RequestBillCommand(orderId));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        return bill.Value;
    }

    private async Task PayAsync(Venue v, BillDetailDto bill, decimal amount)
    {
        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, amount), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
    }

    private async Task HandOverAsync(Venue v, int ticketId)
    {
        AsCashierA(v);
        var handed = await SendAsync(new HandoverKitchenTicketCommand(ticketId, new HandoverRequest()));
        handed.IsSuccess.Should().BeTrue(handed.Error?.Message);
    }

    private async Task CookAsync(Venue v, int ticketId, KitchenOrderStatus until)
    {
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        CurrentUser.DeviceId = null;
        var status = await QueryAsync(db => db.KitchenOrders.Where(k => k.Id == ticketId).Select(k => k.Status).SingleAsync());
        if (status == KitchenOrderStatus.New)
        {
            (await SendAsync(new AcceptKitchenTicketCommand(ticketId))).IsSuccess.Should().BeTrue();
        }

        if (until == KitchenOrderStatus.Ready)
        {
            (await SendAsync(new MarkKitchenTicketReadyCommand(ticketId))).IsSuccess.Should().BeTrue();
        }
    }

    private async Task<OrderSummaryDto?> ActiveRowAsync(int orderId)
    {
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
        return (await SendAsync(new ListActiveOrdersQuery())).Value.SingleOrDefault(o => o.Id == orderId);
    }

    private async Task<IReadOnlyList<OrderSummaryDto>> HistoryAsync(string? search = null)
    {
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
        return (await SendAsync(new ListOrdersQuery(new OrderQuery { Scope = OrderListScope.History, Search = search, PageSize = 200 }))).Value.Items;
    }

    private Task<int> OnlyTicketIdAsync(int orderId) =>
        QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == orderId).Select(k => k.Id).SingleAsync());

    private Task<OrderStatus> OrderStatusAsync(int orderId) =>
        QueryAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync());
}
