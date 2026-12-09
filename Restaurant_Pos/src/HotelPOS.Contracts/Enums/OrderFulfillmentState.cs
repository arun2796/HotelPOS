namespace HotelPOS.Contracts.Enums;

// Whether the food has left the kitchen, derived on the server from the order's kitchen tickets (never stored).
// None: a draft or a cancelled order. Pending: a ticket is still New or Preparing. AwaitingCollection: everything open is Ready
// and waits for the waiter, the counter or the rider. HandedOver: every ticket left the pass (a dine-in shows it as Served).
public enum OrderFulfillmentState
{
    None = 0,
    Pending = 1,
    AwaitingCollection = 2,
    HandedOver = 3,
}
