using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Kitchen;

// Phase 19: Phase 8 kitchen rules (counter handover, recall with a reason, amend slips) and the stock disposition of Phase 11
// (Restock only for food the kitchen has not started; Waste or a started dish is written off and the count stays down).
public class KitchenFlowTests : CashTestBase
{
    public KitchenFlowTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<OrderDetailDto> OrderAsync(Venue v, int tableId, int quantity, OrderType type = OrderType.DineIn)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = type,
            TableId = type == OrderType.DineIn ? tableId : null,
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = quantity } },
            Submit = true,
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value;
    }

    private async Task<int> TicketAsync(int orderId) =>
        (await SendAsync(new GetOrderQuery(orderId))).Value.Tickets.Single().Id;

    private async Task StartAsync(Venue v, int ticketId)
    {
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        (await SendAsync(new StartKitchenTicketCommand(ticketId))).IsSuccess.Should().BeTrue();
    }

    private async Task ReadyAsync(Venue v, int ticketId)
    {
        await StartAsync(v, ticketId);
        (await SendAsync(new MarkKitchenTicketReadyCommand(ticketId))).IsSuccess.Should().BeTrue();
    }

    private async Task CountedAsync(Venue v, int count) =>
        (await SendAsync(new SetMenuItemStockCommand(v.Biryani, new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = count }))).IsSuccess.Should().BeTrue();

    private Task<int> StockAsync(Venue v) => QueryAsync(db => db.MenuItems.Where(i => i.Id == v.Biryani).Select(i => i.StockRemaining ?? -1).SingleAsync());

    private Task<List<(StockMovementType Type, int Changed)>> LedgerAsync(Venue v) =>
        QueryAsync(async db => (await db.StockMovements.Where(m => m.MenuItemId == v.Biryani && m.Type != StockMovementType.Opening)
            .OrderBy(m => m.Id).Select(m => new { m.Type, m.QuantityChanged }).ToListAsync()).Select(m => (m.Type, m.QuantityChanged)).ToList());

    [Fact]
    public async Task CounterHandover_OfAReadyTakeaway_NeedsTheHandoverPermission_NeverAdmin_AndNeverADineInTicket()
    {
        var v = await VenueAsync();
        var takeaway = await OrderAsync(v, 0, 1, OrderType.Takeaway);
        var dineIn = await OrderAsync(v, v.Tables[0], 1);
        var takeawayTicket = await TicketAsync(takeaway.Id);
        var dineInTicket = await TicketAsync(dineIn.Id);
        await ReadyAsync(v, takeawayTicket);
        await ReadyAsync(v, dineInTicket);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new HandoverKitchenTicketCommand(takeawayTicket, new HandoverRequest()))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        (await SendAsync(new HandoverKitchenTicketCommand(takeawayTicket, new HandoverRequest()))).Error!.Code
            .Should().Be(ErrorCodes.Forbidden, "Phase 8 keeps the kitchen floor permissions off Admin");

        AsCashierA(v);
        var dineInTry = await SendAsync(new HandoverKitchenTicketCommand(dineInTicket, new HandoverRequest()));
        await SetSettingAsync(SettingKeys.KitchenAllowCounterHandover, "false");
        var switchedOff = await SendAsync(new HandoverKitchenTicketCommand(takeawayTicket, new HandoverRequest()));
        await SetSettingAsync(SettingKeys.KitchenAllowCounterHandover, "true");
        var handed = await SendAsync(new HandoverKitchenTicketCommand(takeawayTicket, new HandoverRequest { CollectedBy = "Ravi" }));

        dineInTry.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        switchedOff.Error!.Code.Should().Be(ErrorCodes.BusinessRule);
        handed.IsSuccess.Should().BeTrue(handed.Error?.Message);
        var row = await QueryAsync(db => db.KitchenOrders.SingleAsync(k => k.Id == takeawayTicket));
        (row.Status, row.PickupKind, row.CollectedBy, row.CompletedBy).Should().Be((KitchenOrderStatus.Completed, PickupKind.CounterHandover, "Ravi", v.CashierA));
        (await AuditCountAsync("KitchenTicket.HandedOver")).Should().Be(1);
        (await QueryAsync(db => db.KitchenOrders.SingleAsync(k => k.Id == dineInTicket))).Status.Should().Be(KitchenOrderStatus.Ready, "the dine-in ticket was not touched");
    }

    // A ticket closes once: a second path (kitchen Served after a waiter pickup, counter handover after Served, pickup after
    // Served) is an idempotent no-op that keeps the first PickupKind and completer, is not audited again, and never errors.
    [Fact]
    public async Task ACompletedTicket_IsNotCompletedAgain_ByAnotherPickupPath()
    {
        var v = await VenueAsync();
        var dineIn = await OrderAsync(v, v.Tables[0], 1);
        var takeaway = await OrderAsync(v, 0, 1, OrderType.Takeaway);
        var dineInTicket = await TicketAsync(dineIn.Id);
        var takeawayTicket = await TicketAsync(takeaway.Id);
        await ReadyAsync(v, dineInTicket);
        await ReadyAsync(v, takeawayTicket);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new CompleteKitchenTicketCommand(dineInTicket))).IsSuccess.Should().BeTrue();
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var servedAgain = await SendAsync(new ServeKitchenTicketCommand(dineInTicket));
        var served = await SendAsync(new ServeKitchenTicketCommand(takeawayTicket));
        AsCashierA(v);
        var handedAgain = await SendAsync(new HandoverKitchenTicketCommand(takeawayTicket, new HandoverRequest { CollectedBy = "Ravi" }));
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var pickedAgain = await SendAsync(new CompleteKitchenTicketCommand(takeawayTicket));

        servedAgain.IsSuccess.Should().BeTrue(servedAgain.Error?.Message);
        served.IsSuccess.Should().BeTrue(served.Error?.Message);
        handedAgain.IsSuccess.Should().BeTrue(handedAgain.Error?.Message);
        (pickedAgain.IsSuccess || pickedAgain.Error!.Code == ErrorCodes.Forbidden).Should().BeTrue("a late pickup is a no-op or refused, never a crash");
        var d = await QueryAsync(db => db.KitchenOrders.SingleAsync(k => k.Id == dineInTicket));
        var t = await QueryAsync(db => db.KitchenOrders.SingleAsync(k => k.Id == takeawayTicket));
        (d.Status, d.PickupKind, d.CompletedBy).Should().Be((KitchenOrderStatus.Completed, (PickupKind?)PickupKind.WaiterPickup, (int?)v.Waiter));
        (t.Status, t.PickupKind, t.CompletedBy, t.CollectedBy).Should().Be((KitchenOrderStatus.Completed, (PickupKind?)PickupKind.KitchenServed, (int?)v.Cook, (string?)null));
        (await AuditCountAsync("KitchenTicket.Served")).Should().Be(1, "only the takeaway was really served");
        (await AuditCountAsync("KitchenTicket.HandedOver")).Should().Be(0);
        (await AuditCountAsync("KitchenTicket.Completed")).Should().Be(1);
    }

    [Fact]
    public async Task Recall_NeedsAReason_AndAManagerWhenTheSettingSaysSo_AndSendsTheTicketBackToTheStove()
    {
        var v = await VenueAsync();
        var order = await OrderAsync(v, v.Tables[0], 1);
        var ticket = await TicketAsync(order.Id);
        await ReadyAsync(v, ticket);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var byWaiter = await SendAsync(new RecallKitchenTicketCommand(ticket, new RecallRequest { Reason = "Wrong table" }));
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var noReason = await SendAsync(new RecallKitchenTicketCommand(ticket, new RecallRequest { Reason = " " }));
        await SetSettingAsync(SettingKeys.KitchenRecallNeedsApproval, "true");
        var noApproval = await SendAsync(new RecallKitchenTicketCommand(ticket, new RecallRequest { Reason = "Too cold" }));
        var recalled = await SendAsync(new RecallKitchenTicketCommand(ticket, new RecallRequest
        {
            Reason = "Too cold",
            Approval = new ManagerApprovalDto { ApproverUsername = "managerx", ApproverPassword = "secret1" },
        }));

        byWaiter.Error!.Code.Should().Be(ErrorCodes.Forbidden, "KIT-005: a waiter never recalls");
        noReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        noApproval.Error!.Code.Should().Be(ErrorCodes.ApprovalRequired);
        recalled.IsSuccess.Should().BeTrue(recalled.Error?.Message);
        recalled.Value.Status.Should().Be(KitchenOrderStatus.Preparing);
        (await QueryAsync(db => db.AuditLogs.Where(a => a.Action == "KitchenTicket.Recalled").Select(a => a.NewValues!).SingleAsync()))
            .Should().Contain("Too cold", "the reason is on the audit row");
    }

    [Fact]
    public async Task AmendingFoodTheKitchenHasNotStarted_PutsItBackOnTheCount_AndWasteWritesItOffInstead()
    {
        var v = await VenueAsync(2);
        await CountedAsync(v, 10);
        var first = await OrderAsync(v, v.Tables[0], 4);
        var second = await OrderAsync(v, v.Tables[1], 2);
        (await StockAsync(v)).Should().Be(4, "10 - 4 - 2");

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var reduced = await SendAsync(new AmendOrderItemCommand(first.Id, first.Items.Single().Id, new AmendItemRequest { Kind = AmendKind.QtyReduce, NewQuantity = 3, Reason = "Guest changed mind" }));
        reduced.IsSuccess.Should().BeTrue(reduced.Error?.Message);
        (await StockAsync(v)).Should().Be(5, "the unstarted portion goes back");

        var wasted = await SendAsync(new AmendOrderItemCommand(second.Id, second.Items.Single().Id, new AmendItemRequest
        {
            Kind = AmendKind.Cancel, Disposition = StockDisposition.Waste, Reason = "Dropped on the way",
        }));
        wasted.IsSuccess.Should().BeTrue(wasted.Error?.Message);
        (await StockAsync(v)).Should().Be(5, "Waste: the two portions are written off, the count does not come back");

        var ledger = await LedgerAsync(v);
        ledger.Should().Contain((StockMovementType.OrderRelease, 1));
        ledger.Should().Contain(m => m.Type == StockMovementType.Waste && m.Changed == -2);
        var slips = (await SendAsync(new GetKitchenTicketAmendmentsQuery(await TicketAsync(first.Id)))).Value;
        slips.Should().ContainSingle(s => s.Kind == AmendKind.QtyReduce && s.OldQuantity == 4 && s.NewQuantity == 3 && !s.WasteRecorded);
        (await SendAsync(new GetKitchenTicketAmendmentsQuery(await TicketAsync(second.Id)))).Value
            .Should().ContainSingle(s => s.Kind == AmendKind.Cancel && s.WasteRecorded);
    }

    [Fact]
    public async Task AmendingFoodAlreadyBeingCooked_NeedsAReasonAndAManager_AndIsWrittenOffEvenIfRestockWasAsked()
    {
        var v = await VenueAsync();
        await CountedAsync(v, 10);
        var order = await OrderAsync(v, v.Tables[0], 3);
        var ticket = await TicketAsync(order.Id);
        await StartAsync(v, ticket);
        var itemId = order.Items.Single().Id;

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var noManager = await SendAsync(new AmendOrderItemCommand(order.Id, itemId, new AmendItemRequest { Kind = AmendKind.Cancel, Reason = "Guest left" }));
        AsManager(v);
        var noReason = await SendAsync(new AmendOrderItemCommand(order.Id, itemId, new AmendItemRequest { Kind = AmendKind.Cancel }));
        var cancelled = await SendAsync(new AmendOrderItemCommand(order.Id, itemId, new AmendItemRequest
        {
            Kind = AmendKind.Cancel, Disposition = StockDisposition.Restock, Reason = "Guest left",
        }));

        noManager.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        noReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        cancelled.IsSuccess.Should().BeTrue(cancelled.Error?.Message);
        (await StockAsync(v)).Should().Be(7, "Restock never puts a dish the kitchen has started back on the shelf");
        (await LedgerAsync(v)).Should().Contain(m => m.Type == StockMovementType.PreparedCancelled && m.Changed == -3);
        (await SendAsync(new GetKitchenTicketAmendmentsQuery(ticket))).Value.Should().ContainSingle(s => s.Kind == AmendKind.Cancel && s.WasteRecorded);
    }
}
