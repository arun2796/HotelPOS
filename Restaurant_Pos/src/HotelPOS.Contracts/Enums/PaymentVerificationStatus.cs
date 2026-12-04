namespace HotelPOS.Contracts.Enums;

// Where a payment stands in verification (PAY-003). NotRequired: a Manual method, counted at once. Pending: a Gateway method
// waiting for confirmation; the money is not counted yet (PaidAmount, shifts and reports skip the row). Verified: confirmed
// and counted. Failed: the gateway or a manager rejected it and the row never counted. Append-only.
public enum PaymentVerificationStatus
{
    NotRequired = 0,
    Pending = 1,
    Verified = 2,
    Failed = 3,
}
