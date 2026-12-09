using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Orders;

// How many of an order's kitchen tickets are in each state (cancelled tickets are left out).
public readonly record struct TicketTally(int New, int Preparing, int Ready, int Done)
{
    public int Open => New + Preparing + Ready;

    public int Total => Open + Done;
}

// The order's bills that are not voided, summed.
public readonly record struct BillTally(int Bills, int Unsettled, decimal GrandTotal, decimal PaidAmount, int Refunded);

/// <summary>
/// Client UAT 2026-12-09: the order's channel, kitchen, payment and fulfilment are separate facts. The server derives them here
/// from the authoritative kitchen tickets and bills for every order summary, and both clients only display them.
/// </summary>
public static class OrderProgress
{
    // An order is still on the floor's plate until it is closed or cancelled. A Paid order stays active while any kitchen ticket
    // is open (being cooked, or Ready and not yet handed over): payment never confirms that the food left (BD-04b).
    public static bool IsOperationallyActive(OrderStatus status, int openTickets) =>
        status is not (OrderStatus.Completed or OrderStatus.Cancelled) && (status != OrderStatus.Paid || openTickets > 0);

    // The least advanced open ticket speaks for the order (one batch still cooking keeps it Preparing); with every ticket gone
    // from the pass it is Completed (handed over / served). Null when nothing ever went to the kitchen.
    public static KitchenOrderStatus? Kitchen(TicketTally tickets) =>
        tickets.Total == 0 ? null
        : tickets.New > 0 ? KitchenOrderStatus.New
        : tickets.Preparing > 0 ? KitchenOrderStatus.Preparing
        : tickets.Ready > 0 ? KitchenOrderStatus.Ready
        : KitchenOrderStatus.Completed;

    public static OrderFulfillmentState Fulfillment(OrderStatus status, TicketTally tickets) =>
        status is OrderStatus.Draft or OrderStatus.Cancelled ? OrderFulfillmentState.None
        : tickets.New + tickets.Preparing > 0 ? OrderFulfillmentState.Pending
        : tickets.Ready > 0 ? OrderFulfillmentState.AwaitingCollection
        : OrderFulfillmentState.HandedOver;

    public static OrderPaymentState Payment(OrderStatus status, BillTally bills) =>
        bills.Refunded > 0 ? OrderPaymentState.Refunded
        : status is OrderStatus.Paid or OrderStatus.Completed ? OrderPaymentState.Paid
        : bills.PaidAmount > 0m ? OrderPaymentState.PartiallyPaid
        : status is OrderStatus.BillRequested or OrderStatus.Billed || bills.Unsettled > 0 ? OrderPaymentState.BillRequested
        : OrderPaymentState.Unpaid;

    // What is still owed on the bills; zero before a bill exists and once the order is paid.
    public static decimal BalanceDue(OrderStatus status, BillTally bills) =>
        bills.Bills == 0 || status is OrderStatus.Paid or OrderStatus.Completed or OrderStatus.Cancelled
            ? 0m
            : Math.Max(0m, bills.GrandTotal - bills.PaidAmount);
}
