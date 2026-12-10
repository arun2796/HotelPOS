using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Print;

public enum PrintDocumentType
{
    Kot = 1,
    Invoice = 2,
    Receipt = 3,

    // Phase 8 (PRN-005): the CANCEL / AMEND slip a station prints when a line already with the kitchen changes. DocumentId is the KitchenVoidTicket id.
    KotAmendment = 4,
}

public enum PrinterKind
{
    EscPosRaw = 1,
    Network = 2,
    Windows = 3,
}

public enum PrinterModel
{
    Generic = 1,
    Epson = 2,
    Xprinter = 3,
}

public static class PrintLimits
{
    public const int ReasonMaxLength = 300;
    public const int MaxCopies = 5;
    public const int DefaultPort = 9100;
}

// Lives in the terminal's settings.json; the server never sees it.
public sealed record PrinterProfile
{
    public PrinterKind Kind { get; init; } = PrinterKind.EscPosRaw;
    public string PrinterName { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; } = PrintLimits.DefaultPort;
    public int PaperWidthMm { get; init; } = 80;
    public int Copies { get; init; } = 1;
    public PrinterModel Model { get; init; } = PrinterModel.Generic;
    public string? CurrencyFallback { get; init; } = "Rs.";

    // Phase 18 (PRN-006): the cash drawer is wired to this printer's drawer port; the receipt of a cash payment ends with the
    // ESC p kick. DrawerPin 0 = pin 2 (connector 1), 1 = pin 5 (connector 2).
    public bool OpenDrawer { get; init; }
    public int DrawerPin { get; init; }

    public string Target => Kind switch
    {
        PrinterKind.Network => $"{Host}:{Port}",
        _ => PrinterName,
    };
}

public sealed record KotLine
{
    public string Name { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<string> Modifiers { get; init; } = Array.Empty<string>();
    public bool IsCancelled { get; init; }
    public decimal? UnitPrice { get; init; }

    // Parcel (takeaway packing) and the seat the dish is for; the seat is also at the front of Notes.
    public bool IsParcel { get; init; }
    public string? SeatCode { get; init; }

    // Joined tables (MT5): the table the dish is served at; the printout groups the lines under it when there are two or more.
    public string? ServingTableCode { get; init; }

    // Client UAT 2026-12-10: the chairs this dish is served to ("T01-C1, T01-C3"); null = the whole party.
    public string? ServingLabel { get; init; }

    // Name already reads "Chicken Biryani (Half)"; the portion on its own, for a renderer that styles it separately. Null for one price.
    public string? PortionName { get; init; }
    public decimal? PortionQuantity { get; init; }
    public string? PortionUnit { get; init; }
}

// One line of a CANCEL / AMEND slip: what the kitchen must stop making or change.
public sealed record KotAmendmentLine
{
    public AmendKind Kind { get; init; }
    public string Name { get; init; } = string.Empty;
    public int OldQuantity { get; init; }
    public int NewQuantity { get; init; }
    public string? OldNote { get; init; }
    public string? NewNote { get; init; }
    public string? Reason { get; init; }
}

public sealed record KitchenTicketDocument
{
    // Phase 14: copy and template in force. CopyNumber 0 is a preview; 1 the original; later copies say DUPLICATE.
    public int CopyNumber { get; init; }
    public string? CopyLabel { get; init; }
    public long? PrintLogId { get; init; }
    public TemplateLayout? Template { get; init; }
    public int? TemplateVersion { get; init; }

    public int TicketId { get; init; }
    public string TicketNumber { get; init; } = string.Empty;
    public int OrderNumber { get; init; }
    public int BatchNumber { get; init; }
    public bool IsAddition { get; init; }
    public string TableCode { get; init; } = string.Empty;

    // The seat group this ticket is for ("T01A+B"); null for the whole table. Each seat group has its own ticket.
    public string? SeatGroup { get; init; }

    // The tables merged into this one ("T05, T06"); null when the table is not merged.
    public string? MergedWith { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? BillLetter { get; init; }
    public string? SeatingLabel { get; init; }
    public string? KotHeader { get; init; }

    // Client UAT 2026-12-10: the serving destination of this ticket ("T01-C1", "Whole party", "Per dish"); SeatingLabel is the party's
    // context. SeatingChairs: the party's chairs by table as stored ("T01:1,2;T02:1"), so a renderer never folds T01-C1 and T02-C1 together.
    public string? ServingLabel { get; init; }
    public string? SeatingChairs { get; init; }

    // Phase 8 (KIT-010): where the order is now when that differs from the table the ticket was created for ("now at T07").
    public string? NowAtTableCode { get; init; }

    // Phase 8 (PRN-005): set only on a KotAmendment slip. "CANCEL" or "AMEND"; the lines are in AmendmentLines, Items stays empty.
    public string? SlipKind { get; init; }
    public string? SlipNumber { get; init; }
    public IReadOnlyList<KotAmendmentLine> AmendmentLines { get; init; } = Array.Empty<KotAmendmentLine>();
    public string WaiterName { get; init; } = string.Empty;
    public string StationCode { get; init; } = string.Empty;
    public string StationName { get; init; } = string.Empty;
    public int GuestCount { get; init; }
    public string? OrderNotes { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime PrintedAtUtc { get; init; }

    // Phase 18: printed under the copy label of a ticket or slip that a person asked to print again.
    public string? ReprintReason { get; init; }
    public bool ShowPrices { get; init; }
    public string CurrencySymbol { get; init; } = string.Empty;
    public IReadOnlyList<KotLine> Items { get; init; } = Array.Empty<KotLine>();
}

public sealed record InvoiceLine
{
    public string Name { get; init; } = string.Empty;
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal LineSubtotal { get; init; }
    public decimal TaxRatePercent { get; init; }

    // The line's share of the bill discount, and its HSN/SAC code (Phase 14).
    public decimal DiscountAmount { get; init; }
    public string? HsnSac { get; init; }
    public decimal TaxAmount { get; init; }

    // Name already reads "Chicken Biryani (Half)"; the portion on its own, null for an item with one price.
    public string? PortionName { get; init; }
    public decimal? PortionQuantity { get; init; }
    public string? PortionUnit { get; init; }
}

// One row per tax rate with its central and state halves, for the rate-wise GST table.
public sealed record TaxRateRow
{
    public decimal RatePercent { get; init; }
    public decimal TaxableAmount { get; init; }
    public decimal CentralTax { get; init; }
    public decimal StateTax { get; init; }
    public decimal TaxAmount { get; init; }
}

public sealed record HsnSummaryRow
{
    public string HsnSac { get; init; } = string.Empty;
    public decimal RatePercent { get; init; }
    public decimal TaxableAmount { get; init; }
    public decimal TaxAmount { get; init; }
}

public sealed record TaxRow
{
    public string Label { get; init; } = string.Empty;
    public decimal RatePercent { get; init; }
    public decimal TaxableAmount { get; init; }
    public decimal TaxAmount { get; init; }
}

public sealed record InvoicePaymentLine
{
    public string Method { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string? Reference { get; init; }
    public bool IsRefund { get; init; }
}

public sealed record InvoiceCustomer
{
    public string? Name { get; init; }
    public string? Phone { get; init; }
    public string? Gstin { get; init; }
}

public sealed record InvoiceDocument
{
    // Phase 14: copy and template in force. CopyNumber 0 is a preview; 1 the original; later copies say DUPLICATE.
    public int CopyNumber { get; init; }
    public string? CopyLabel { get; init; }
    public long? PrintLogId { get; init; }
    public TemplateLayout? Template { get; init; }
    public int? TemplateVersion { get; init; }
    public byte[]? LogoPng { get; init; }
    public string? UpiQrPayload { get; init; }
    public byte[]? UpiQrPng { get; init; }
    public IReadOnlyList<TaxRateRow> TaxRates { get; init; } = Array.Empty<TaxRateRow>();
    public IReadOnlyList<HsnSummaryRow> HsnSummary { get; init; } = Array.Empty<HsnSummaryRow>();

    public int BillId { get; init; }
    public int BillNumber { get; init; }
    public string? InvoiceNumber { get; init; }
    public DateTime IssuedAtUtc { get; init; }
    public DateTime PrintedAtUtc { get; init; }
    public string RestaurantName { get; init; } = string.Empty;
    public string? Address { get; init; }
    public string? Phone { get; init; }
    public string? Gstin { get; init; }
    public string CurrencySymbol { get; init; } = string.Empty;
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? SeatingLabel { get; init; }

    // Client UAT 2026-12-10: the chairs by table as stored on the bill ("T01:1,2;T02:1,2"); ChairNumbers alone folds T01-C1 and T02-C1 together.
    public string? SeatingChairs { get; init; }
    public bool ShowChairColumn { get; init; }
    public int OrderNumber { get; init; }
    public string WaiterName { get; init; } = string.Empty;
    public int GuestCount { get; init; }
    public InvoiceCustomer? Customer { get; init; }
    public IReadOnlyList<InvoiceLine> Lines { get; init; } = Array.Empty<InvoiceLine>();
    public decimal Subtotal { get; init; }
    public string? DiscountLabel { get; init; }
    public decimal DiscountAmount { get; init; }
    public decimal TaxableAmount { get; init; }
    public IReadOnlyList<TaxRow> TaxRows { get; init; } = Array.Empty<TaxRow>();
    public decimal TaxAmount { get; init; }
    public decimal RoundOff { get; init; }
    public decimal GrandTotal { get; init; }
    public IReadOnlyList<InvoicePaymentLine> Payments { get; init; } = Array.Empty<InvoicePaymentLine>();
    public decimal PaidAmount { get; init; }
    public decimal BalanceDue { get; init; }
    public bool IsCancelled { get; init; }
    public string? CancelReason { get; init; }
    public string? Footer { get; init; }
    public int Copies { get; init; } = 1;
}

public sealed record ReceiptDocument
{
    // Phase 14: copy and template in force. CopyNumber 0 is a preview; 1 the original; later copies say DUPLICATE.
    public int CopyNumber { get; init; }
    public string? CopyLabel { get; init; }
    public long? PrintLogId { get; init; }
    public TemplateLayout? Template { get; init; }
    public int? TemplateVersion { get; init; }
    public byte[]? LogoPng { get; init; }

    public int PaymentId { get; init; }
    public int BillId { get; init; }
    public string? InvoiceNumber { get; init; }
    public string RestaurantName { get; init; } = string.Empty;
    public string CurrencySymbol { get; init; } = string.Empty;
    public string TableCode { get; init; } = string.Empty;
    public string? BillLetter { get; init; }
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public string? SeatingLabel { get; init; }

    // Client UAT 2026-12-10: the chairs by table as stored on the bill ("T01:1,2;T02:1,2"); ChairNumbers alone folds T01-C1 and T02-C1 together.
    public string? SeatingChairs { get; init; }
    public bool ShowChairColumn { get; init; }
    public int OrderNumber { get; init; }
    public string Method { get; init; } = string.Empty;

    // Phase 18 (PRN-006): the payment method is cash, so a printer wired to the cash drawer opens it after this receipt
    // (also for a cash refund or reversal: the drawer is opened to hand money out).
    public bool IsCash { get; init; }
    public decimal Amount { get; init; }
    public decimal? TenderedAmount { get; init; }
    public decimal? ChangeAmount { get; init; }
    public string? Reference { get; init; }
    public bool IsRefund { get; init; }
    public string? RefundReason { get; init; }
    public DateTime PaidAtUtc { get; init; }
    public DateTime PrintedAtUtc { get; init; }
    public string ReceivedBy { get; init; } = string.Empty;
    public decimal GrandTotal { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal BalanceDue { get; init; }
    public string? Footer { get; init; }
}

public sealed record ReprintRequest
{
    public PrintDocumentType DocumentType { get; init; }
    public int EntityId { get; init; }
    public string Reason { get; init; } = string.Empty;
}

public sealed record TestPrintDocument
{
    public string DeviceName { get; init; } = string.Empty;
    public string ProfileName { get; init; } = string.Empty;
    public string Target { get; init; } = string.Empty;
    public DateTime PrintedAtUtc { get; init; }
}
