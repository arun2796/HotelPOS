using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Application.Features.Templates;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Printing;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Print;

// Builds the render model of every printed document from persisted rows, the Settings table and the template in
// force (Phase 7 documents, extended in Phase 14). The template changes presentation only: amounts, tax and numbers
// always come from the bill.
internal sealed class PrintDocuments
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly PrintSources _sources;
    private readonly DocumentTemplates _templates;
    private readonly IQrCodeRenderer _qr;
    private readonly ILogoStore _logos;

    public PrintDocuments(
        IAppDbContext db,
        ICurrentUser currentUser,
        IClock clock,
        PrintSources sources,
        DocumentTemplates templates,
        IQrCodeRenderer qr,
        ILogoStore logos)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _sources = sources;
        _templates = templates;
        _qr = qr;
        _logos = logos;
    }

    private bool IsDesk => HotelPOS.Application.Features.Security.StaffScope.IsDesk(_currentUser);

    public async Task<Result<object>> BuildAsync(PrintDocumentType type, int id, CancellationToken cancellationToken) => type switch
    {
        PrintDocumentType.Kot => Box(await KotAsync(id, null, cancellationToken)),
        PrintDocumentType.Invoice => Box(await InvoiceAsync(id, null, cancellationToken)),
        PrintDocumentType.KotAmendment => Box(await AmendmentSlipAsync(id, cancellationToken)),
        _ => Box(await ReceiptAsync(id, null, cancellationToken)),
    };

    // The copy fields of a reserved copy, on any of the printed documents. The label comes from the log entry (PRN-002: only a
    // printed original makes later copies DUPLICATEs).
    public static object WithCopy(object document, PrintLogEntry entry) => document switch
    {
        KitchenTicketDocument kot => kot with { CopyNumber = entry.CopyNumber, CopyLabel = entry.KitchenCopyLabel, PrintLogId = entry.Id, ReprintReason = entry.ReprintReason },
        InvoiceDocument invoice => invoice with { CopyNumber = entry.CopyNumber, CopyLabel = entry.CopyLabel, PrintLogId = entry.Id },
        ReceiptDocument receipt => receipt with { CopyNumber = entry.CopyNumber, CopyLabel = entry.CopyLabel, PrintLogId = entry.Id },
        _ => document,
    };

    public Task<Result<KitchenTicketDocument>> KotAsync(int ticketId, TemplateLayout? layout, CancellationToken cancellationToken) => KotCoreAsync(ticketId, layout, cancellationToken);

    // Client UAT 2026-12-10: the chairs of a bill by table as stored ("T01:1,2;T02:1"): the bill's own once it has a seating snapshot (never
    // re-read after departure, unmerge or a move), else the chairs its order holds now. Null when they sit on one table (the flat list says it all).
    private async Task<string?> SeatingChairsAsync(bool useSnapshot, string? storedChairs, int orderId, string? tableCode, CancellationToken cancellationToken)
    {
        if (useSnapshot)
        {
            return storedChairs?.Contains(':') == true ? storedChairs : null;
        }

        var refs = await HotelPOS.Application.Features.Floor.OrderChairRefs.ActiveAsync(_db, orderId, cancellationToken);
        var label = HotelPOS.Contracts.Floor.SeatingLabel.Create(tableCode, null, refs);
        return label.SpansTables ? label.StoredChairs : null;
    }

    internal static string FormatKotHeader(string tableCode, IReadOnlyList<int> chairNumbers, int orderNumber, string waiterName, string? servingLabel = null)
    {
        var tablePart = tableCode.StartsWith("Table ", StringComparison.OrdinalIgnoreCase) ? tableCode : $"Table {tableCode}";
        var parts = new List<string> { tablePart };
        // Client UAT 2026-12-10: dishes for specific chairs name those chairs ("Serve T01-C1"), never the party's other chairs.
        if (!string.IsNullOrWhiteSpace(servingLabel) && !string.Equals(servingLabel, HotelPOS.Contracts.Floor.SeatingLabel.WholePartyLabel, StringComparison.OrdinalIgnoreCase))
        {
            parts.Add(HotelPOS.Contracts.Floor.SeatingLabel.ServeText(servingLabel));
        }
        else if (chairNumbers.Count > 0)
        {
            parts.Add($"Chairs {string.Join(",", chairNumbers)}");
        }

        parts.Add($"Order #{orderNumber}");
        if (!string.IsNullOrWhiteSpace(waiterName))
        {
            parts.Add(waiterName);
        }

        return string.Join(" - ", parts);
    }

    private async Task<Result<KitchenTicketDocument>> KotCoreAsync(int ticketId, TemplateLayout? layout, CancellationToken cancellationToken)
    {
        var ticket = await _db.KitchenOrders.AsNoTracking()
            .Include(k => k.Order).ThenInclude(o => o!.Table).ThenInclude(t => t!.MergedTables)
            .Include(k => k.Items).ThenInclude(i => i.OrderItem).ThenInclude(oi => oi!.Modifiers)
            .FirstOrDefaultAsync(k => k.Id == ticketId, cancellationToken);
        if (ticket?.Order is null)
        {
            return AppErrors.NotFound("Ticket", ticketId);
        }

        var order = ticket.Order;
        var station = await _db.PreparationStations.AsNoTracking()
            .Where(s => s.Id == ticket.PreparationStationId)
            .Select(s => new { s.Code, s.Name })
            .FirstOrDefaultAsync(cancellationToken);
        var chairNumbers = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .OrderBy(oc => oc.Chair!.Number)
            .Select(oc => oc.Chair!.Number)
            .ToListAsync(cancellationToken);
        if (chairNumbers.Count == 0)
        {
            var itemChairIds = ticket.Items.Where(i => i.OrderItem?.ChairId != null).Select(i => i.OrderItem!.ChairId!.Value).Distinct().ToList();
            if (itemChairIds.Count > 0)
            {
                chairNumbers = await _db.Chairs.AsNoTracking()
                    .Where(c => itemChairIds.Contains(c.Id))
                    .OrderBy(c => c.Number)
                    .Select(c => c.Number)
                    .ToListAsync(cancellationToken);
            }
        }

        var settings = await _sources.SettingsAsync(cancellationToken);
        var template = await TemplateAsync(PrintDocumentType.Kot, layout, cancellationToken);
        var showPrices = template.Layout.KotShowPrices
            ?? string.Equals(settings.GetValueOrDefault(SettingKeys.KotShowPrices), "true", StringComparison.OrdinalIgnoreCase);
        // KIT-010: the header the ticket was created with; rows from before Phase 8 fall back to the live table, chairs and waiter.
        var liveTableCode = order.Table?.Code ?? OrderChannels.TableLabel(order.OrderType, order.OrderNumber, null);
        var tableCode = string.IsNullOrWhiteSpace(ticket.TableLabelAtCreate) ? liveTableCode : ticket.TableLabelAtCreate;
        var waiterName = string.IsNullOrWhiteSpace(ticket.WaiterNameAtCreate) ? await _sources.UserNameAsync(order.WaiterId, cancellationToken) : ticket.WaiterNameAtCreate;
        if (ticket.ChairsLabelAtCreate is not null)
        {
            chairNumbers = HotelPOS.Contracts.Floor.SeatingLabel.ParseChairsCsv(ticket.ChairsLabelAtCreate).ToList();
        }

        // Client UAT 2026-12-09 (merged tables): a ticket of joined tables stored its chairs by table ("T05:1-4;T06:1,2").

        var seating = ticket.ChairsLabelAtCreate?.Contains(':') == true

            ? HotelPOS.Contracts.Floor.SeatingLabel.FromOrder(order.OrderType, tableCode, order.BillLetter, HotelPOS.Contracts.Floor.SeatingLabel.ParseChairRefs(ticket.ChairsLabelAtCreate, tableCode))

            : HotelPOS.Contracts.Floor.SeatingLabel.FromOrder(order.OrderType, tableCode, order.BillLetter, chairNumbers);

        // Client UAT 2026-12-10: the chairs each dish is served to, and the ticket's destination from them; the party's seating is context.
        var legacyServing = await HotelPOS.Application.Features.Floor.ServingChairs.LegacyLabelsAsync(_db, ticket.Items.Select(i => i.OrderItem), cancellationToken);
        var dineIn = order.OrderType == OrderType.DineIn;
        string? LineServing(KitchenOrderItem i) => dineIn ? HotelPOS.Application.Features.Floor.ServingChairs.LabelOf(i.OrderItem, legacyServing) : null;
        var servingLabel = dineIn
            ? HotelPOS.Contracts.Floor.SeatingLabel.TicketServingLabel(ticket.Items.Where(i => !i.IsCancelled).Select(LineServing), seating.Chairs.Count > 0)
            : null;

        return new KitchenTicketDocument
        {
            NowAtTableCode = string.Equals(tableCode, liveTableCode, StringComparison.OrdinalIgnoreCase) ? null : liveTableCode,
            Template = template.Layout,
            TemplateVersion = template.Version,
            TicketId = ticket.Id,
            TicketNumber = ticket.TicketNumber,
            OrderNumber = order.OrderNumber,
            BatchNumber = ticket.BatchNumber,
            IsAddition = ticket.BatchNumber > 1,
            TableCode = tableCode,
            SeatGroup = ticket.SeatCode,
            BillLetter = seating.BillLetter,
            ChairNumbers = seating.Chairs,
            SeatingLabel = seating.IsEmpty ? null : seating.FormatHeader(),
            KotHeader = seating.FormatKotHeader(order.OrderType, order.OrderNumber, waiterName, tableCode, servingLabel),
            ServingLabel = servingLabel,
            SeatingChairs = seating.Chairs.Count > 0 ? seating.StoredChairs : null,
            MergedWith = order.Table is { MergedTables.Count: > 0 } merged
                ? string.Join(", ", merged.MergedTables.Select(t => t.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
                : null,
            WaiterName = waiterName,
            StationCode = station?.Code ?? string.Empty,
            StationName = station?.Name ?? string.Empty,
            GuestCount = order.GuestCount,
            OrderNotes = order.Notes,
            CreatedAtUtc = ticket.CreatedAt,
            PrintedAtUtc = _clock.UtcNow,
            ShowPrices = showPrices,
            CurrencySymbol = settings.GetValueOrDefault(SettingKeys.CurrencySymbol) ?? string.Empty,
            Items = ticket.Items.OrderBy(i => i.Id).Select(i => new KotLine
            {
                Name = i.OrderItem?.DisplayName ?? string.Empty,
                Quantity = i.Quantity,
                Notes = KitchenTickets.SeatNotes(i.OrderItem?.SeatCode, i.OrderItem?.Notes),
                Modifiers = i.OrderItem?.Modifiers.Select(m => m.Name).ToList() ?? new List<string>(),
                IsCancelled = i.IsCancelled,
                IsParcel = i.OrderItem?.IsParcel ?? false,
                SeatCode = i.OrderItem?.SeatCode,
                ServingTableCode = i.OrderItem?.ServingTableCode,
                ServingLabel = LineServing(i),
                UnitPrice = showPrices ? i.OrderItem?.UnitPrice : null,
                PortionName = i.OrderItem?.PortionName,
                PortionQuantity = i.OrderItem?.PortionQuantity,
                PortionUnit = i.OrderItem?.PortionUnit,
            }).ToList(),
        };
    }

    // PRN-005: the CANCEL / AMEND slip of one void ticket. It is a KitchenTicketDocument without Items; the header is the original
    // ticket's (KIT-010) so the station matches the slip to the paper it already holds.
    public async Task<Result<KitchenTicketDocument>> AmendmentSlipAsync(int voidTicketId, CancellationToken cancellationToken)
    {
        var slip = await _db.KitchenVoidTickets.AsNoTracking()
            .Include(v => v.Amendments)
            .FirstOrDefaultAsync(v => v.Id == voidTicketId, cancellationToken);
        if (slip is null)
        {
            return AppErrors.NotFound("Cancellation slip", voidTicketId);
        }

        var original = await KotCoreAsync(slip.KitchenOrderId, null, cancellationToken);
        if (original.IsFailure)
        {
            return original.Error!;
        }

        return original.Value with
        {
            SlipKind = slip.IsCancel ? "CANCEL" : "AMEND",
            SlipNumber = slip.SlipNumber,
            Items = Array.Empty<KotLine>(),
            CreatedAtUtc = slip.CreatedAt,
            AmendmentLines = slip.Amendments.OrderBy(a => a.Id).Select(a => new KotAmendmentLine
            {
                Kind = a.Kind,
                Name = a.ItemName,
                OldQuantity = a.OldQuantity,
                NewQuantity = a.NewQuantity,
                OldNote = a.OldNote,
                NewNote = a.NewNote,
                Reason = a.Reason,
            }).ToList(),
        };
    }

    // Managers, cashiers and waiters. A waiter only prints the invoices of their own orders unless any waiter may edit
    // orders.
    public async Task<Result<InvoiceDocument>> InvoiceAsync(int billId, TemplateLayout? layout, CancellationToken cancellationToken)
    {
        var bill = await _db.Bills.AsNoTracking().Include(b => b.Items).Include(b => b.Payments)
            .FirstOrDefaultAsync(b => b.Id == billId, cancellationToken);
        if (bill is null)
        {
            return AppErrors.NotFound("Bill", billId);
        }

        if (HotelPOS.Application.Features.Security.StaffScope.IsWaiterOnly(_currentUser) && bill.WaiterId != _currentUser.UserId
            && !await _db.BoolSettingAsync(SettingKeys.AllowAnyWaiterToEditOrders, false, cancellationToken))
        {
            return AppErrors.Forbidden("This invoice belongs to another waiter's order.");
        }

        var order = await _db.Orders.AsNoTracking().Where(o => o.Id == bill.OrderId)
            .Select(o => new { o.OrderNumber, o.GuestCount, o.BillLetter, o.OrderType })
            .FirstAsync(cancellationToken);
        var useSnapshot = bill.Status is BillStatus.Finalized or BillStatus.Settled || !string.IsNullOrWhiteSpace(bill.SeatingLabelSnapshot);
        IReadOnlyList<int> chairNumbers;
        string? billLetter;
        if (useSnapshot)
        {
            billLetter = bill.BillLetter ?? order.BillLetter;
            chairNumbers = HotelPOS.Contracts.Floor.SeatingLabel.ParseChairsCsv(bill.ChairNumbersCsv);
        }
        else
        {
            billLetter = order.BillLetter;
            chairNumbers = await _db.OrderChairs.AsNoTracking()
                .Where(oc => oc.OrderId == bill.OrderId && oc.IsActive)
                .OrderBy(oc => oc.Chair!.Number)
                .Select(oc => oc.Chair!.Number)
                .ToListAsync(cancellationToken);
            if (chairNumbers.Count == 0)
            {
                chairNumbers = await _db.OrderChairs.AsNoTracking()
                    .Where(oc => oc.OrderId == bill.OrderId)
                    .OrderBy(oc => oc.Chair!.Number)
                    .Select(oc => oc.Chair!.Number)
                    .Distinct()
                    .ToListAsync(cancellationToken);
            }
        }
        // Client UAT 2026-12-10: joined tables keep each table's chairs on the invoice (Tables T01 + T02, T01 chairs / T02 chairs), from the
        // bill's stored seating once it has one, else from the chairs the order holds now (the pre-payment bill).
        var seatingChairs = await SeatingChairsAsync(useSnapshot, bill.ChairNumbersCsv, bill.OrderId, bill.TableCode, cancellationToken);
        var invoiceSeating = order.OrderType != OrderType.DineIn
            ? HotelPOS.Contracts.Floor.SeatingLabel.Empty
            : HotelPOS.Contracts.Floor.SeatingLabel.ForDocument(bill.TableCode, billLetter, chairNumbers, seatingChairs);
        var invoiceSeatingText = useSnapshot && !string.IsNullOrWhiteSpace(bill.SeatingLabelSnapshot)
            ? bill.SeatingLabelSnapshot
            : invoiceSeating.IsEmpty ? null : invoiceSeating.FormatHeader();
        var settings = await _sources.SettingsAsync(cancellationToken);
        var showChairColumn = bool.TryParse(settings.GetValueOrDefault(SettingKeys.ShowChairColumnOnBill), out var scc) && scc;
        var template = await TemplateAsync(PrintDocumentType.Invoice, layout, cancellationToken);
        var methods = await _db.PaymentMethods.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var discountName = bill.DiscountId is { } discountId
            ? await _db.Discounts.AsNoTracking().Where(d => d.Id == discountId).Select(d => d.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        var copies = int.TryParse(settings.GetValueOrDefault(SettingKeys.PrintInvoiceCopies), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c)
            ? Math.Clamp(c, 1, PrintLimits.MaxCopies)
            : 1;
        var items = bill.Items.OrderBy(i => i.Id).ToList();

        // Seller block and supply type as issued (BIL-007, BIL-006); an older bill without a snapshot reads the live settings.
        var seller = SellerSnapshots.Read(bill.SellerSnapshotJson);
        var sellerGstin = seller is not null ? seller.Gstin : PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.Gstin));
        var interState = HotelPOS.Domain.Gst.GstSupply.IsInterState(
            seller is not null ? seller.StateCode : Contracts.Gst.Gstin.StateCode(sellerGstin), bill.PlaceOfSupply);

        var document = new InvoiceDocument
        {
            BillId = bill.Id,
            BillNumber = bill.BillNumber,
            InvoiceNumber = bill.InvoiceNumber,
            IssuedAtUtc = bill.FinalizedAt ?? bill.CreatedAt,
            PrintedAtUtc = _clock.UtcNow,
            RestaurantName = (seller is not null ? seller.Name : settings.GetValueOrDefault(SettingKeys.RestaurantName)) ?? string.Empty,
            Address = seller is not null ? PrintSources.Blank(seller.Address) : PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.Address)),
            Phone = seller is not null ? PrintSources.Blank(seller.Phone) : PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.Phone)),
            Gstin = sellerGstin,
            CurrencySymbol = settings.GetValueOrDefault(SettingKeys.CurrencySymbol) ?? string.Empty,
            TableCode = bill.TableCode,
            BillLetter = billLetter,
            ChairNumbers = chairNumbers,
            SeatingLabel = invoiceSeatingText,
            SeatingChairs = invoiceSeating.SpansTables ? invoiceSeating.StoredChairs : null,
            ShowChairColumn = showChairColumn,
            OrderNumber = order.OrderNumber,
            WaiterName = await _sources.UserNameAsync(bill.WaiterId, cancellationToken),
            GuestCount = order.GuestCount,
            Customer = bill.CustomerName is null && bill.CustomerPhone is null && bill.CustomerGstin is null
                ? null
                : new InvoiceCustomer { Name = bill.CustomerName, Phone = bill.CustomerPhone, Gstin = bill.CustomerGstin },
            Lines = items.Select(i => new InvoiceLine
            {
                // A once-per-line parcel charge is inside LineSubtotal but not in the unit price, so the line says so ("Idli (Parcel) +5 packing").
                Name = i.LinePackaging > 0
                    ? $"{i.DisplayName} +{i.LinePackaging.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} packing"
                    : i.DisplayName,
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice + i.ModifiersAmount,
                PortionName = i.PortionName,
                PortionQuantity = i.PortionQuantity,
                PortionUnit = i.PortionUnit,
                HsnSac = i.HsnSac,
                LineSubtotal = i.LineSubtotal,
                TaxRatePercent = i.TaxRatePercent,
                DiscountAmount = i.DiscountShare,
                TaxAmount = i.TaxAmount,
            }).ToList(),
            Subtotal = bill.Subtotal,
            DiscountLabel = bill.DiscountAmount > 0 ? DiscountLabel(bill, discountName) : bill.ItemDiscountAmount > 0 ? "Item discount" : null,
            DiscountAmount = bill.DiscountAmount + bill.ItemDiscountAmount,
            TaxableAmount = bill.TaxableAmount,
            TaxRows = TaxRows(items, bill, template.Layout.GstBreakup, settings.GetValueOrDefault(SettingKeys.TaxSplitDisplay), interState),
            TaxRates = interState ? Array.Empty<TaxRateRow>() : TaxRates(items),
            TaxAmount = bill.TaxAmount,
            RoundOff = bill.RoundOff,
            GrandTotal = bill.GrandTotal,
            Payments = bill.Payments.OrderBy(p => p.PaidAt).ThenBy(p => p.Id).Select(p => new InvoicePaymentLine
            {
                Method = methods.GetValueOrDefault(p.PaymentMethodId, string.Empty),
                Amount = p.Amount,
                Reference = p.Reference,
                IsRefund = p.IsRefund,
            }).ToList(),
            PaidAmount = bill.PaidAmount,
            BalanceDue = bill.BalanceDue,
            IsCancelled = bill.Status == BillStatus.Voided,
            CancelReason = bill.VoidReason,
            Footer = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.ReceiptFooter)),
            Copies = copies,
        };

        return Decorate(document, template, settings);
    }

    public async Task<Result<ReceiptDocument>> ReceiptAsync(int paymentId, TemplateLayout? layout, CancellationToken cancellationToken)
    {
        var payment = await _db.Payments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId, cancellationToken);
        if (payment is null)
        {
            return AppErrors.NotFound("Payment", paymentId);
        }

        var bill = await _db.Bills.AsNoTracking().FirstAsync(b => b.Id == payment.BillId, cancellationToken);
        var order = await _db.Orders.AsNoTracking().Where(o => o.Id == bill.OrderId)
            .Select(o => new { o.OrderNumber, o.OrderType, o.BillLetter })
            .FirstAsync(cancellationToken);
        var useSnapshot = bill.Status is BillStatus.Finalized or BillStatus.Settled || !string.IsNullOrWhiteSpace(bill.SeatingLabelSnapshot);
        var chairNumbers = useSnapshot
            ? HotelPOS.Contracts.Floor.SeatingLabel.ParseChairsCsv(bill.ChairNumbersCsv)
            : await _db.OrderChairs.AsNoTracking()
                .Where(oc => oc.OrderId == bill.OrderId)
                .OrderBy(oc => oc.Chair!.Number)
                .Select(oc => oc.Chair!.Number)
                .Distinct()
                .ToListAsync(cancellationToken);
        var billLetter = bill.BillLetter ?? order.BillLetter;
        var receiptSeatingChairs = await SeatingChairsAsync(useSnapshot, bill.ChairNumbersCsv, bill.OrderId, bill.TableCode, cancellationToken);
        var seating = order.OrderType != OrderType.DineIn
            ? HotelPOS.Contracts.Floor.SeatingLabel.Empty
            : HotelPOS.Contracts.Floor.SeatingLabel.ForDocument(bill.TableCode, billLetter, chairNumbers, receiptSeatingChairs);
        var seatingText = useSnapshot && !string.IsNullOrWhiteSpace(bill.SeatingLabelSnapshot)
            ? bill.SeatingLabelSnapshot
            : seating.IsEmpty ? null : seating.FormatHeader();
        var settings = await _sources.SettingsAsync(cancellationToken);
        var template = await TemplateAsync(PrintDocumentType.Receipt, layout, cancellationToken);
        var method = await _db.PaymentMethods.AsNoTracking().Where(m => m.Id == payment.PaymentMethodId).Select(m => new { m.Name, m.Code }).FirstOrDefaultAsync(cancellationToken);

        return new ReceiptDocument
        {
            Template = template.Layout,
            TemplateVersion = template.Version,
            LogoPng = Logo(template.Layout, settings),
            PaymentId = payment.Id,
            BillId = bill.Id,
            InvoiceNumber = bill.InvoiceNumber,
            RestaurantName = (SellerSnapshots.Read(bill.SellerSnapshotJson)?.Name ?? settings.GetValueOrDefault(SettingKeys.RestaurantName)) ?? string.Empty,
            CurrencySymbol = settings.GetValueOrDefault(SettingKeys.CurrencySymbol) ?? string.Empty,
            TableCode = bill.TableCode,
            BillLetter = billLetter,
            ChairNumbers = chairNumbers,
            SeatingLabel = seatingText,
            SeatingChairs = seating.SpansTables ? seating.StoredChairs : null,
            OrderNumber = order.OrderNumber,
            Method = method?.Name ?? string.Empty,
            IsCash = method?.Code == HotelPOS.Contracts.Billing.PaymentMethodCodes.Cash,
            Amount = Math.Abs(payment.Amount),
            TenderedAmount = payment.TenderedAmount,
            ChangeAmount = payment.ChangeAmount,
            Reference = payment.Reference,
            IsRefund = payment.IsRefund,
            RefundReason = payment.RefundReason,
            PaidAtUtc = payment.PaidAt,
            PrintedAtUtc = _clock.UtcNow,
            ReceivedBy = await _sources.UserNameAsync(payment.ReceivedBy, cancellationToken),
            GrandTotal = bill.GrandTotal,
            PaidAmount = bill.PaidAmount - bill.RefundedAmount,
            BalanceDue = bill.BalanceDue,
            Footer = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.ReceiptFooter)),
        };
    }

    // Sample documents for the Template Studio preview (no bill chosen): realistic lines, the restaurant's own header.
    public async Task<object> SampleAsync(PrintDocumentType type, TemplateLayout layout, CancellationToken cancellationToken)
    {
        var settings = await _sources.SettingsAsync(cancellationToken);
        var template = new TemplateInForce(layout, null);
        var now = _clock.UtcNow;
        var name = settings.GetValueOrDefault(SettingKeys.RestaurantName) ?? "Restaurant";
        var symbol = settings.GetValueOrDefault(SettingKeys.CurrencySymbol) ?? string.Empty;
        var footer = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.ReceiptFooter));
        switch (type)
        {
            case PrintDocumentType.Kot:
                var showPrices = layout.KotShowPrices
                    ?? string.Equals(settings.GetValueOrDefault(SettingKeys.KotShowPrices), "true", StringComparison.OrdinalIgnoreCase);
                return new KitchenTicketDocument
                {
                    Template = layout,
                    TicketNumber = "1025-1",
                    OrderNumber = 1025,
                    BatchNumber = 1,
                    TableCode = "T05",
                    WaiterName = "Arun",
                    StationCode = "MAIN",
                    StationName = "Main Kitchen",
                    GuestCount = 4,
                    OrderNotes = "Birthday table",
                    CreatedAtUtc = now,
                    PrintedAtUtc = now,
                    ShowPrices = showPrices,
                    CurrencySymbol = symbol,
                    Items = new[]
                    {
                        new KotLine { Name = "Chicken Biryani (Half)", Quantity = 2, Notes = "less oil", Modifiers = new[] { "Spicy" }, UnitPrice = showPrices ? 260m : null },
                        new KotLine { Name = "Butter Naan", Quantity = 4, UnitPrice = showPrices ? 50m : null },
                        new KotLine { Name = "Paneer Tikka", Quantity = 1, UnitPrice = showPrices ? 240m : null },
                    },
                };
            case PrintDocumentType.Receipt:
                return new ReceiptDocument
                {
                    Template = layout,
                    LogoPng = Logo(layout, settings),
                    InvoiceNumber = "INV-SAMPLE-0001",
                    RestaurantName = name,
                    CurrencySymbol = symbol,
                    TableCode = "T04",
                    OrderNumber = 1019,
                    Method = "Cash",
                    IsCash = true,
                    Amount = 964m,
                    TenderedAmount = 1000m,
                    ChangeAmount = 36m,
                    PaidAtUtc = now,
                    PrintedAtUtc = now,
                    ReceivedBy = _currentUser.UserName ?? "Cashier",
                    GrandTotal = 964m,
                    PaidAmount = 964m,
                    Footer = footer,
                };
            default:
                var lines = new[]
                {
                    new InvoiceLine { Name = "Chicken Biryani (Half)", Quantity = 2, UnitPrice = 260m, LineSubtotal = 520m, TaxRatePercent = 5m, DiscountAmount = 78m, TaxAmount = 22.1m },
                    new InvoiceLine { Name = "Butter Naan", Quantity = 4, UnitPrice = 50m, LineSubtotal = 200m, TaxRatePercent = 5m, DiscountAmount = 30m, TaxAmount = 8.5m },
                    new InvoiceLine { Name = "Fresh Lime Soda", Quantity = 3, UnitPrice = 60m, LineSubtotal = 180m, TaxRatePercent = 5m, DiscountAmount = 27m, TaxAmount = 7.65m },
                    new InvoiceLine { Name = "Gulab Jamun", Quantity = 2, UnitPrice = 90m, LineSubtotal = 180m, TaxRatePercent = 5m, DiscountAmount = 27m, TaxAmount = 7.65m },
                };
                var split = layout.GstBreakup == GstBreakupStyle.SplitRows || layout.GstBreakup == GstBreakupStyle.RateTable
                    || (layout.GstBreakup == GstBreakupStyle.FollowSetting && string.Equals(settings.GetValueOrDefault(SettingKeys.TaxSplitDisplay), "CGST_SGST", StringComparison.OrdinalIgnoreCase));
                var taxRows = layout.GstBreakup == GstBreakupStyle.SingleLine
                    ? new[] { new TaxRow { Label = "GST", RatePercent = 5m, TaxableAmount = 918m, TaxAmount = 45.9m } }
                    : split
                        ? new[]
                        {
                            new TaxRow { Label = "CGST 2.5%", RatePercent = 2.5m, TaxableAmount = 918m, TaxAmount = 22.95m },
                            new TaxRow { Label = "SGST 2.5%", RatePercent = 2.5m, TaxableAmount = 918m, TaxAmount = 22.95m },
                        }
                        : new[] { new TaxRow { Label = "GST 5%", RatePercent = 5m, TaxableAmount = 918m, TaxAmount = 45.9m } };
                var sample = new InvoiceDocument
                {
                    BillNumber = 42,
                    InvoiceNumber = "INV-SAMPLE-0001",
                    IssuedAtUtc = now,
                    PrintedAtUtc = now,
                    RestaurantName = name,
                    Address = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.Address)),
                    Phone = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.Phone)),
                    Gstin = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.Gstin)) ?? "33ABCDE1234F1Z5",
                    CurrencySymbol = symbol,
                    TableCode = "T04",
                    OrderNumber = 1019,
                    WaiterName = "Arun",
                    GuestCount = 4,
                    Customer = new InvoiceCustomer { Name = "Ravi Kumar", Phone = "98400 12345" },
                    Lines = lines,
                    Subtotal = 1080m,
                    DiscountLabel = "Regular 15%",
                    DiscountAmount = 162m,
                    TaxableAmount = 918m,
                    TaxRows = taxRows,
                    TaxRates = new[] { new TaxRateRow { RatePercent = 5m, TaxableAmount = 918m, CentralTax = 22.95m, StateTax = 22.95m, TaxAmount = 45.9m } },
                    TaxAmount = 45.9m,
                    RoundOff = 0.10m,
                    GrandTotal = 964m,
                    PaidAmount = 0m,
                    BalanceDue = 964m,
                    Footer = footer,
                };
                return Decorate(sample, template, settings);
        }
    }

    private async Task<TemplateInForce> TemplateAsync(PrintDocumentType type, TemplateLayout? layout, CancellationToken cancellationToken) =>
        layout is null ? await _templates.ActiveAsync(type, cancellationToken) : new TemplateInForce(layout, null);

    // Template-driven additions: HSN/SAC codes, the UPI payment QR and the logo.
    private InvoiceDocument Decorate(InvoiceDocument document, TemplateInForce template, IReadOnlyDictionary<string, string> settings)
    {
        var layout = template.Layout;
        var lines = document.Lines;
        var hsn = Array.Empty<HsnSummaryRow>() as IReadOnlyList<HsnSummaryRow>;
        if (layout.Columns.Contains(TemplateColumn.HsnSac))
        {
            var sac = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.DefaultSacCode));
            lines = lines.Select(l => l with { HsnSac = l.HsnSac ?? sac }).ToList();
            hsn = lines.Where(l => l.HsnSac is not null && l.TaxRatePercent > 0)
                .GroupBy(l => (l.HsnSac!, l.TaxRatePercent))
                .OrderBy(g => g.Key.Item1, StringComparer.Ordinal).ThenBy(g => g.Key.TaxRatePercent)
                .Select(g =>
                {
                    var taxable = g.Sum(l => l.LineSubtotal - l.DiscountAmount);
                    return new HsnSummaryRow
                    {
                        HsnSac = g.Key.Item1,
                        RatePercent = g.Key.TaxRatePercent,
                        TaxableAmount = taxable,
                        TaxAmount = g.Sum(l => l.TaxAmount),
                    };
                })
                .ToList();
        }

        string? payload = null;
        byte[]? qr = null;
        var vpa = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.UpiVpa));
        if (layout.ShowUpiQr && vpa is not null && !document.IsCancelled && document.BalanceDue > 0)
        {
            var payee = PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.UpiPayeeName)) ?? document.RestaurantName;
            payload = UpiPayload(vpa, payee, document.BalanceDue, document.InvoiceNumber ?? "Bill " + document.BillNumber.ToString(CultureInfo.InvariantCulture));
            qr = _qr.Png(payload);
        }

        return document with
        {
            Template = layout,
            TemplateVersion = template.Version,
            Lines = lines,
            HsnSummary = hsn,
            UpiQrPayload = payload,
            UpiQrPng = qr,
            LogoPng = Logo(layout, settings),
        };
    }

    // upi://pay?pa=<vpa>&pn=<payee>&am=<amount>&cu=INR&tn=<invoice>, as read by every UPI app.
    public static string UpiPayload(string vpa, string payee, decimal amount, string note) =>
        "upi://pay?pa=" + Uri.EscapeDataString(vpa)
        + "&pn=" + Uri.EscapeDataString(payee)
        + "&am=" + amount.ToString("0.00", CultureInfo.InvariantCulture)
        + "&cu=INR"
        + "&tn=" + Uri.EscapeDataString(note);

    private byte[]? Logo(TemplateLayout layout, IReadOnlyDictionary<string, string> settings) =>
        layout.ShowLogo ? _logos.Read(PrintSources.Blank(settings.GetValueOrDefault(SettingKeys.LogoFile))) : null;

    private static IReadOnlyList<TaxRow> TaxRows(IReadOnlyList<BillItem> items, Bill bill, GstBreakupStyle style, string? splitSetting, bool interState)
    {
        if (style == GstBreakupStyle.SingleLine)
        {
            return bill.TaxAmount == 0
                ? Array.Empty<TaxRow>()
                : new[] { new TaxRow { Label = "GST", RatePercent = 0m, TaxableAmount = bill.TaxableAmount, TaxAmount = bill.TaxAmount } };
        }

        var mode = style is GstBreakupStyle.SplitRows or GstBreakupStyle.RateTable ? "CGST_SGST" : splitSetting;
        return BillTaxBreakup.For(items, mode, interState)
            .Select(t => new TaxRow { Label = t.Label, RatePercent = t.RatePercent, TaxableAmount = t.TaxableAmount, TaxAmount = t.TaxAmount })
            .ToList();
    }

    private static IReadOnlyList<TaxRateRow> TaxRates(IReadOnlyList<BillItem> items)
    {
        // The halves come from the same split as the CGST/SGST rows, so the table and the rows always agree.
        var split = BillTaxBreakup.For(items, "CGST_SGST");
        return split.Chunk(2).Select(pair => new TaxRateRow
        {
            RatePercent = pair[0].RatePercent * 2,
            TaxableAmount = pair[0].TaxableAmount,
            CentralTax = pair[0].TaxAmount,
            StateTax = pair.Length > 1 ? pair[1].TaxAmount : 0m,
            TaxAmount = pair.Sum(p => p.TaxAmount),
        }).ToList();
    }

    private static string DiscountLabel(Bill bill, string? discountName)
    {
        var name = discountName ?? bill.DiscountReason ?? "Discount";
        return bill.DiscountType == DiscountType.Percentage
            ? string.Create(CultureInfo.InvariantCulture, $"{name} {bill.DiscountValue:0.##}%")
            : name;
    }

    private static Result<object> Box<T>(Result<T> result)
        where T : class =>
        result.IsSuccess ? Result<object>.Ok(result.Value) : Result<object>.Failure(result.Error!);
}
