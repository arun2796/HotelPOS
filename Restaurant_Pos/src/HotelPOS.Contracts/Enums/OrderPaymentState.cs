namespace HotelPOS.Contracts.Enums;

// What the guest has paid for an order, derived on the server from the order's bills and payments (never stored). Shown as its
// own badge beside the kitchen badge, so "Paid" never hides food that is still cooking (client UAT 2026-12-09).
public enum OrderPaymentState
{
    Unpaid = 1,
    BillRequested = 2,
    PartiallyPaid = 3,
    Paid = 4,
    Refunded = 5,
}
