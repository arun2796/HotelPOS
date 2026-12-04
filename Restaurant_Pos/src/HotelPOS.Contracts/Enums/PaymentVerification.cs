namespace HotelPOS.Contracts.Enums;

// How a payment method's money is confirmed (PAY-003). Manual: the cashier checks the terminal or phone and types the
// reference. Gateway: reserved for a payment gateway callback; no gateway ships yet. Append-only.
public enum PaymentVerification
{
    Manual = 0,
    Gateway = 1,
}
