using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Billing;

// PAY-004: the terminal tells the server how the receipt of a payment ended, so the closed bill can show "receipt not printed" and offer a reprint.
// Never creates an invoice or a payment.
public sealed record RecordReceiptPrintRequest
{
    public ReceiptPrintStatus Status { get; init; }
}

// BIL-012: one bill for several orders that already have an unpaid bill. The first id is the target (its order keeps the bill); the others are merged into it.
public sealed record CombineBillsRequest
{
    public IReadOnlyList<int> BillIds { get; init; } = Array.Empty<int>();
}
