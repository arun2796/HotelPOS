namespace HotelPOS.Contracts.Enums;

// How a kitchen ticket left the pass (persisted as its int; append only). Completed alone could not tell a waiter who
// carried the food from a cashier whose payment closed it (KIT-004).
public enum PickupKind
{
    WaiterPickup = 1,
    CounterHandover = 2,
    // Legacy (BD-04b): payment used to close a Ready ticket with this kind. Nothing produces it any more; old rows keep it and are still displayed.
    SettledHandover = 3,
    ManagerOverride = 4,
    // The kitchen screen's "Served" tap: the cook gave the Ready food out and cleared the ticket.
    KitchenServed = 5,
}
