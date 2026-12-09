using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;

namespace HotelPOS.Desktop.Modules.Orders;

/// <summary>Opens Closed Bills searched for one order's bill on the day it closed (History's Receipt button).</summary>
public sealed record ClosedBillFocus(string Search, DateTime? Day);

/// <summary>Active or History: the two views of Orders and My Orders (client UAT 2026-12-09).</summary>
public sealed record OrderScopeOption(OrderListScope Scope, string Label);

/// <summary>
/// Client UAT 2026-12-09: the actions both order lists offer beside a row, with the same rules on both screens.
/// </summary>
internal static class OrderListActions
{
    public static readonly IReadOnlyList<OrderScopeOption> Scopes = new[]
    {
        new OrderScopeOption(OrderListScope.Active, "Active"),
        new OrderScopeOption(OrderListScope.History, "Completed / history"),
    };

    // Every event after which a row's kitchen, payment or handover state may differ. The lists reload through a coalescing
    // RefreshCoordinator, so a burst (payment + table + ticket) costs one GET.
    public static readonly string[] RefreshEvents =
    {
        HubEvents.OrderCreated, HubEvents.OrderUpdated, HubEvents.OrderCancelled, HubEvents.TableStatusChanged,
        HubEvents.OrderAccepted, HubEvents.OrderPreparing, HubEvents.OrderReady, HubEvents.OrderServed,
        HubEvents.BillRequested, HubEvents.BillUpdated, HubEvents.PaymentCompleted,
        HubEvents.KitchenTicketCreated, HubEvents.KitchenTicketUpdated, HubEvents.KitchenTicketHandedOver,
    };

    // Bill is offered only while money is still owed: a paid order that is still cooking has nothing to bill.
    public static bool MayBill(OrderSummaryDto order) =>
        order.OrderType != OrderType.DineIn
        && order.Status is not (OrderStatus.Draft or OrderStatus.Cancelled or OrderStatus.Completed)
        && order.PaymentState is OrderPaymentState.Unpaid or OrderPaymentState.BillRequested or OrderPaymentState.PartiallyPaid;

    // Counter handover (kitchen.handover; never Admin, whose kitchen view is read-only): a takeaway or delivery with Ready food.
    public static bool MayHandOver(OrderSummaryDto order) =>
        order.OrderType != OrderType.DineIn && order.ReadyTicketCount > 0 && order.Status != OrderStatus.Cancelled;

    public static bool HasReceipt(OrderSummaryDto order) =>
        order.BillTotal is not null && order.PaymentState is OrderPaymentState.Paid or OrderPaymentState.Refunded;

    // Hands over every Ready ticket of the order. Returns what to tell the user.
    public static async Task<(bool Ok, string Message)> HandOverAsync(OrderSummaryDto order, IOrdersApi orders, IKitchenApi kitchen)
    {
        var detail = await orders.GetAsync(order.Id);
        if (!detail.Success || detail.Data is null)
        {
            return (false, ApiFailures.Describe(detail));
        }

        var ready = detail.Data.Tickets.Where(t => t.Status == KitchenOrderStatus.Ready).ToList();
        if (ready.Count == 0)
        {
            return (false, $"Nothing of order #{order.OrderNumber} is ready to hand over.");
        }

        foreach (var ticket in ready)
        {
            var handed = await kitchen.HandoverAsync(ticket.Id, null);
            if (!handed.Success)
            {
                return (false, $"Ticket {ticket.TicketNumber}: {ApiFailures.Describe(handed)}");
            }
        }

        var who = order.OrderType == OrderType.Delivery ? "the rider" : "the customer";
        return (true, $"Order #{order.OrderNumber} handed over to {who}.");
    }

    public static Task OpenReceiptAsync(OrderSummaryDto order, INavigationService navigation) =>
        navigation.NavigateToAsync(ModuleRegistry.ClosedBills,
            new ClosedBillFocus(order.OrderNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), order.ClosedAtUtc?.ToLocalTime().Date));
}
