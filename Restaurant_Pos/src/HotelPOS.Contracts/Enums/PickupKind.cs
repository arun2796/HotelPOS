namespace HotelPOS.Contracts.Enums;

// How a kitchen ticket left the pass (persisted as its int; append only). Completed alone could not tell a waiter who
// carried the food from a cashier whose payment closed it (KIT-004).
public enum PickupKind
{
    WaiterPickup = 1,
    CounterHandover = 2,
    SettledHandover = 3,
    ManagerOverride = 4,
}
