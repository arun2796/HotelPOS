namespace HotelPOS.Contracts.Enums;

// PAY-004: what became of the receipt of a payment. Append-only: stored as a number.
public enum ReceiptPrintStatus
{
    // Nothing printed it yet (or nobody asked: no printer set up, auto-print off, a payment made before this existed).
    NotRequested = 0,
    Printed = 1,
    Failed = 2,
}
