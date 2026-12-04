using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Billing;

// BIL-001 / KIT-002: settling a bill must leave tickets the kitchen has not finished on the kitchen board.
public class SettleKitchenTests : CashTestBase
{
    protected override bool OpensCounterShifts => true;

    public SettleKitchenTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task SettlingATakeawayBeforeItIsCooked_KeepsTheTicketOnTheKitchenBoard_AndClosesTheOrderWhenItIsHandedOver()
    {
        var v = await VenueAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var order = (await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway,
            GuestCount = 1,
            Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }))).Value;
        var bill = (await SendAsync(new RequestBillCommand(order.Id))).Value;

        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);

        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Paid, "food is still being cooked, so the order is paid but not closed");
        var ticket = (await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == order.Id).SingleAsync()));
        ticket.Status.Should().Be(KitchenOrderStatus.New);
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var board = (await SendAsync(new ListKitchenTicketsQuery(new KitchenTicketQuery()))).Value;
        board.Tickets.Should().ContainSingle(t => t.Id == ticket.Id && t.Status == KitchenOrderStatus.New, "paid food that is not cooked must still reach the cook");

        (await SendAsync(new AcceptKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        (await SendAsync(new StartKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        (await SendAsync(new MarkKitchenTicketReadyCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Paid, "ready food is not yet handed over");

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new CompleteKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        (await OrderStatusAsync(order.Id)).Should().Be(OrderStatus.Completed);
    }

    // FPG-KITCHEN (owner decision BD-04b, replaces the Phase 2B rule "payment closes Ready tickets"): payment never confirms physical
    // collection, so a paid dine-in order with Ready food stays Paid and the ticket stays Ready until the waiter picks it up.
    [Fact]
    public async Task SettlingADineInWithReadyFood_LeavesTheReadyTicketOpen_AndTheOrderPaid_UntilPickup()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        var orderId = bill.OrderId;
        await CompleteKitchenAsync(v, orderId);

        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);

        (await OrderStatusAsync(orderId)).Should().Be(OrderStatus.Paid);
        (await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == orderId).Select(k => k.Status).ToListAsync()))
            .Should().OnlyContain(s => s == KitchenOrderStatus.Ready);
    }

    // KIT-004: only a real waiter pickup is "picked by me". Payment no longer closes tickets, so SettledHandover rows only exist from
    // before the owner decision (BD-04b); they stay excluded from the history of a waiter who happens to have settled the bill.
    [Fact]
    public async Task PickedHistoryForWaiter_ExcludesSettledHandovers()
    {
        var v = await VenueAsync();
        var picked = await BillAsync(v, v.Tables[0], quantity: 1);
        var settled = await BillAsync(v, v.Tables[1], quantity: 1);
        await CompleteKitchenAsync(v, picked.OrderId);
        await CompleteKitchenAsync(v, settled.OrderId);
        var pickedTicket = (await SendAsync(new GetOrderQuery(picked.OrderId))).Value.Tickets.Single().Id;
        var settledTicket = (await SendAsync(new GetOrderQuery(settled.OrderId))).Value.Tickets.Single().Id;

        // Phase 8 (KIT-003): the order's own waiter carries it (a manager doing it would be an override, which is not "picked by me").
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new CompleteKitchenTicketCommand(pickedTicket))).IsSuccess.Should().BeTrue();
        AsCashierA(v);
        (await SendAsync(new AddPaymentCommand(settled.Id, Card(settled, settled.GrandTotal), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        // A pre-decision row: payment used to close the Ready ticket as SettledHandover (such history rows are untouched, append-only).
        await QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE "KitchenOrders" SET "Status" = {(int)KitchenOrderStatus.Completed}, "CompletedAt" = {Clock.UtcNow}, "PickupKind" = {(int)PickupKind.SettledHandover} WHERE "Id" = {settledTicket}"""));
        // The worst case for the filter: the very same waiter settled that bill.
        await QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"""UPDATE "KitchenOrders" SET "CompletedBy" = {v.Waiter} WHERE "Id" = {settledTicket}"""));

        // The default waiter role cannot read the kitchen board; this waiter was granted kitchen.view for the check.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.Permissions = CurrentUser.Permissions.Append(Permissions.KitchenView).ToList();
        var all = (await SendAsync(new ListCompletedKitchenTicketsQuery(null))).Value.Tickets;
        var mine = (await SendAsync(new ListCompletedKitchenTicketsQuery(null, PickedByMe: true))).Value.Tickets;

        all.Select(t => (t.Id, t.PickupKind)).Should().BeEquivalentTo(new (int, PickupKind?)[]
        {
            (pickedTicket, PickupKind.WaiterPickup),
            (settledTicket, PickupKind.SettledHandover),
        });
        mine.Select(t => t.Id).Should().Equal(pickedTicket);
    }

    private Task<OrderStatus> OrderStatusAsync(int orderId) =>
        QueryAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync());
}
