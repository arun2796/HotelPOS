namespace HotelPOS.Contracts.Enums;

// GET api/orders?scope=: Active = still being worked on (OrderProgress.IsOperationallyActive); History = closed, cancelled, or
// paid with nothing left in the kitchen. Omitted = every order, as before.
public enum OrderListScope
{
    Active = 1,
    History = 2,
}
