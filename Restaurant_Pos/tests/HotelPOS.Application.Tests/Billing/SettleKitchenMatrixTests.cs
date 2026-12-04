using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Security.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Billing;

// FPG-KITCHEN (owner decision BD-04b): PAYMENT NEVER CONFIRMS PHYSICAL FOOD COLLECTION. Money and food move separately:
// the bill is Settled by payment, the ticket is Completed (Picked) only by an authorised waiter pickup or a counter handover,
// and an order is Completed only when it is both paid and every ticket is picked or handed over. Every combination of
// settlement x kitchen progress is pinned here.
public class SettleKitchenMatrixTests : CashTestBase
{
    protected override bool OpensCounterShifts => true;

    public SettleKitchenMatrixTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // ---- dine-in: payment x kitchen progress ----

    [Fact]
    public async Task DineIn_PaidBeforeTheKitchenAccepts_TicketStaysNew_OnTheBoard_AndTheOrderCompletesOnlyAfterPickup()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        await PayAsync(v, bill);

        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Paid);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        ticket.Status.Should().Be(KitchenOrderStatus.New);
        (await BoardAsync(v)).Should().ContainSingle(t => t.Id == ticket.Id && t.Status == KitchenOrderStatus.New);

        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Paid, "cooked and paid is still not collected");
        await PickupAsync(v, ticket.Id);

        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Completed);
        (await OnlyTicketAsync(bill.OrderId)).PickupKind.Should().Be(PickupKind.WaiterPickup);
    }

    [Fact]
    public async Task DineIn_PaidWhilePreparing_TicketKeepsCooking_AndStaysOnTheBoard()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Preparing);
        await PayAsync(v, bill);

        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Paid);
        (await OnlyTicketAsync(bill.OrderId)).Status.Should().Be(KitchenOrderStatus.Preparing);
        (await BoardAsync(v)).Should().ContainSingle(t => t.Id == ticket.Id && t.Status == KitchenOrderStatus.Preparing);

        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Paid);
        await PickupAsync(v, ticket.Id);
        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task DineIn_PaidWhenReady_TicketStaysReadyAndVisible_UntilTheWaiterConfirmsPickup()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);

        await PayAsync(v, bill);

        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Paid, "paying does not carry the food to the table");
        var afterPay = await OnlyTicketAsync(bill.OrderId);
        afterPay.Status.Should().Be(KitchenOrderStatus.Ready);
        afterPay.PickupKind.Should().BeNull("no pickup kind is produced by a payment any more");
        afterPay.CompletedAt.Should().BeNull();
        (await BoardAsync(v)).Should().ContainSingle(t => t.Id == ticket.Id && t.Status == KitchenOrderStatus.Ready, "Ready food stays on the board until picked");

        // The waiter's own pickup list still shows it, and the order offers the Serve action.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new GetWaiterHomeQuery())).Value.ReadyTickets.Should().ContainSingle(t => t.Id == ticket.Id, "a paid order's Ready food is still waiting for the waiter");
        (await SendAsync(new GetOrderCapabilitiesQuery(bill.OrderId))).Value.Actions.Should().Contain(OrderActions.Serve);

        // The cashier who took the money cannot confirm pickup; the waiter can.
        AsCashierA(v);
        (await SendAsync(new CompleteKitchenTicketCommand(ticket.Id))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
        (await OnlyTicketAsync(bill.OrderId)).Status.Should().Be(KitchenOrderStatus.Ready);
        await PickupAsync(v, ticket.Id);

        var picked = await OnlyTicketAsync(bill.OrderId);
        (picked.Status, picked.PickupKind, picked.CompletedBy).Should().Be((KitchenOrderStatus.Completed, PickupKind.WaiterPickup, v.Waiter));
        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Completed);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new GetWaiterHomeQuery())).Value.ReadyTickets.Should().BeEmpty();
    }

    [Fact]
    public async Task DineIn_PaidAfterPickup_CompletesTheOrderAtPayment()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        await PickupAsync(v, ticket.Id);

        await PayAsync(v, bill);

        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Completed, "paid and every ticket picked");
        (await OnlyTicketAsync(bill.OrderId)).PickupKind.Should().Be(PickupKind.WaiterPickup);
    }

    [Fact]
    public async Task DineIn_PartialPayment_DoesNotTouchTickets_AndPickupStillWorks_ThenTheRestOfThePaymentCompletesTheOrder()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);

        AsCashierA(v);
        var part = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 100m, 100m), Guid.NewGuid()));
        part.IsSuccess.Should().BeTrue(part.Error?.Message);

        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Billed, "only part of the bill is paid");
        (await OnlyTicketAsync(bill.OrderId)).Status.Should().Be(KitchenOrderStatus.Ready);
        await PickupAsync(v, ticket.Id);
        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Billed, "picked, but not paid: the order is not complete");
        (await OnlyTicketAsync(bill.OrderId)).Status.Should().Be(KitchenOrderStatus.Completed);

        AsCashierA(v);
        var rest = await SendAsync(new AddPaymentCommand(bill.Id, Cash(part.Value, part.Value.GrandTotal - 100m), Guid.NewGuid()));
        rest.IsSuccess.Should().BeTrue(rest.Error?.Message);
        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Completed, "now both paid and picked");
    }

    [Fact]
    public async Task DineIn_RefundAfterPickup_LeavesTheTicketPickedAndTheOrderCompleted()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        await PickupAsync(v, ticket.Id);
        AsCashierA(v);
        var paid = (await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, bill.GrandTotal, bill.GrandTotal), Guid.NewGuid()))).Value;

        AsManagerOnCounterA(v);
        var refund = await SendAsync(new RefundPaymentCommand(bill.Id, new RefundRequest
        {
            PaymentId = paid.Payments.Single().Id, Amount = 50m, Reason = "Cold food", RowVersion = paid.RowVersion,
        }, Guid.NewGuid()));

        refund.IsSuccess.Should().BeTrue(refund.Error?.Message);
        var after = await OnlyTicketAsync(bill.OrderId);
        (after.Status, after.PickupKind).Should().Be((KitchenOrderStatus.Completed, PickupKind.WaiterPickup), "money back does not un-pick the food");
        (await OrderStatusAsync(bill.OrderId)).Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task DineIn_TwoTickets_PaidOrderCompletesOnlyWhenTheLastOneIsPicked()
    {
        var v = await VenueAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var order = (await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0], GuestCount = 2, Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }))).Value;
        (await SendAsync(new AppendOrderItemsCommand(order.Id, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;
        var tickets = (await SendAsync(new GetOrderQuery(order.Id))).Value.Tickets.OrderBy(t => t.BatchNumber).ToList();
        tickets.Should().HaveCount(2);
        foreach (var t in tickets)
        {
            await CookAsync(v, t.Id, KitchenOrderStatus.Ready);
        }

        await PayAsync(v, bill);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Paid);
        await PickupAsync(v, tickets[0].Id);
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Paid, "one ticket is still on the pass");
        await PickupAsync(v, tickets[1].Id);

        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Completed);
    }

    // ---- takeaway: payment x counter handover ----

    [Fact]
    public async Task Takeaway_PaidWhenReady_StaysOnTheCounterList_UntilAnAuthorisedCounterHandover()
    {
        var v = await VenueAsync();
        var (orderId, bill) = await TakeawayBillAsync(v);
        var ticket = await OnlyTicketAsync(orderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);

        await PayAsync(v, bill);

        (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Paid);
        (await OnlyTicketAsync(orderId)).Status.Should().Be(KitchenOrderStatus.Ready);
        (await BoardAsync(v)).Should().ContainSingle(t => t.Id == ticket.Id && t.Status == KitchenOrderStatus.Ready);
        AsCashierA(v);
        (await SendAsync(new HotelPOS.Application.Features.Billing.Queries.GetCashierWorkspaceQuery())).Value.CounterTickets
            .Should().ContainSingle(t => t.TicketId == ticket.Id, "a paid takeaway still waits at the counter");

        // The kitchen cannot hand food over; the cashier with kitchen.handover can.
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        (await SendAsync(new HandoverKitchenTicketCommand(ticket.Id, new HandoverRequest()))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
        AsCashierA(v);
        var handed = await SendAsync(new HandoverKitchenTicketCommand(ticket.Id, new HandoverRequest { CollectedBy = "Ravi" }));

        handed.IsSuccess.Should().BeTrue(handed.Error?.Message);
        var done = await OnlyTicketAsync(orderId);
        (done.Status, done.PickupKind, done.CollectedBy).Should().Be((KitchenOrderStatus.Completed, PickupKind.CounterHandover, "Ravi"));
        (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task Takeaway_HandedOverBeforePayment_CompletesTheOrderAtPayment()
    {
        var v = await VenueAsync();
        var (orderId, bill) = await TakeawayBillAsync(v);
        var ticket = await OnlyTicketAsync(orderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        AsCashierA(v);
        (await SendAsync(new HandoverKitchenTicketCommand(ticket.Id, new HandoverRequest()))).IsSuccess.Should().BeTrue();
        (await OrderStatusAsync(orderId)).Should().NotBe(OrderStatus.Completed, "not paid yet");

        await PayAsync(v, bill);

        (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task Takeaway_PaidBeforeCooked_StaysOnTheBoard_ThenReadyThenHandedOver()
    {
        var v = await VenueAsync();
        var (orderId, bill) = await TakeawayBillAsync(v);
        await PayAsync(v, bill);
        var ticket = await OnlyTicketAsync(orderId);

        (await BoardAsync(v)).Should().ContainSingle(t => t.Id == ticket.Id);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Paid);
        AsCashierA(v);
        (await SendAsync(new HandoverKitchenTicketCommand(ticket.Id, new HandoverRequest()))).IsSuccess.Should().BeTrue();

        (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task DineInTicket_CannotBeCounterHandedOver_EvenWhenPaid()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        await PayAsync(v, bill);

        AsCashierA(v);
        var refused = await SendAsync(new HandoverKitchenTicketCommand(ticket.Id, new HandoverRequest()));

        refused.IsFailure.Should().BeTrue();
        (await OnlyTicketAsync(bill.OrderId)).Status.Should().Be(KitchenOrderStatus.Ready);
    }

    [Fact]
    public async Task NoSettlementPath_ProducesTheLegacySettledHandoverKind()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var ticket = await OnlyTicketAsync(bill.OrderId);
        await CookAsync(v, ticket.Id, KitchenOrderStatus.Ready);
        await PayAsync(v, bill);
        await PickupAsync(v, ticket.Id);

        (await QueryAsync(db => db.KitchenOrders.CountAsync(k => k.PickupKind == PickupKind.SettledHandover))).Should().Be(0);
    }

    // ---- helpers ----

    private async Task PayAsync(Venue v, BillDetailDto bill)
    {
        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
    }

    private async Task PickupAsync(Venue v, int ticketId)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var picked = await SendAsync(new CompleteKitchenTicketCommand(ticketId));
        picked.IsSuccess.Should().BeTrue(picked.Error?.Message);
    }

    private async Task CookAsync(Venue v, int ticketId, KitchenOrderStatus until)
    {
        var (user, name, roles, device) = (CurrentUser.UserId, CurrentUser.UserName, CurrentUser.Roles, CurrentUser.DeviceId);
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        CurrentUser.DeviceId = null;
        (await SendAsync(new AcceptKitchenTicketCommand(ticketId))).IsSuccess.Should().BeTrue();
        if (until == KitchenOrderStatus.Ready)
        {
            (await SendAsync(new MarkKitchenTicketReadyCommand(ticketId))).IsSuccess.Should().BeTrue();
        }

        CurrentUser.SignIn(user ?? 0, name ?? string.Empty, roles.ToArray());
        CurrentUser.DeviceId = device;
    }

    private async Task<IReadOnlyList<KitchenTicketDto>> BoardAsync(Venue v)
    {
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        CurrentUser.DeviceId = null;
        return (await SendAsync(new ListKitchenTicketsQuery(new KitchenTicketQuery()))).Value.Tickets;
    }

    private Task<HotelPOS.Domain.Kitchen.KitchenOrder> OnlyTicketAsync(int orderId) =>
        QueryAsync(db => db.KitchenOrders.AsNoTracking().Where(k => k.OrderId == orderId).SingleAsync());

    private Task<OrderStatus> OrderStatusAsync(int orderId) =>
        QueryAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync());

    private async Task<(int OrderId, BillDetailDto Bill)> TakeawayBillAsync(Venue v)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var order = (await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway,
            GuestCount = 1,
            Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }))).Value;
        return (order.Id, (await SendAsync(new RequestBillCommand(order.Id))).Value);
    }
}
