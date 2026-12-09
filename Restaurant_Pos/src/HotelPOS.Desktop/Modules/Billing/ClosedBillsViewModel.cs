using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Billing;

public sealed record OrderTypeFilterOption(OrderType? Type, string Label);

public sealed record ClosedBillRow(BillSummaryDto Bill)
{
    public string Invoice => Bill.InvoiceNumber ?? $"Bill {Bill.BillNumber}";

    public string TimeText => (Bill.SettledAtUtc ?? Bill.VoidedAtUtc)?.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) ?? string.Empty;

    public string TotalText => Money.Format(Bill.GrandTotal);

    public string StatusText => Bill.Status == BillStatus.Voided ? "Voided"
        : Bill.PaymentStatus == PaymentStatus.Refunded ? "Refunded"
        : Bill.RefundedAmount > 0 ? $"Paid · {Money.Format(Bill.RefundedAmount)} back"
        : "Paid";
}

public sealed record PaymentRow(PaymentDto Payment)
{
    public string Text => Payment.RefundOfPaymentId is null
        ? $"{Payment.MethodName}{(Payment.Reference is null ? string.Empty : " · " + Payment.Reference)}"
        : $"Refund · {Payment.MethodName} · {Payment.RefundReason}";

    public string AmountText => Money.Format(Payment.Amount);

    public string Detail => $"{Payment.PaidAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)} · {Payment.ReceivedBy}";

    public bool CanRefund => Payment.RefundableAmount > 0;
}

public sealed partial class ClosedBillsViewModel : ViewModelBase, INavigationAware, IRefreshable
{
    private readonly IBillingApi _billingApi;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;
    private readonly IDocumentPrinter _printer;
    private readonly IPrintApi _printApi;
    private readonly IFilePicker _files;
    private List<ClosedBillRow> _allBills = new();

    public ClosedBillsViewModel(IBillingApi billingApi, IDialogService dialogs, INotificationService notifications, IDocumentPrinter printer, IPrintApi printApi, IFilePicker files)
    {
        _billingApi = billingApi;
        _dialogs = dialogs;
        _notifications = notifications;
        _printer = printer;
        _printApi = printApi;
        _files = files;

        OrderTypeFilters = new[]
        {
            new OrderTypeFilterOption(null, "All"),
            new OrderTypeFilterOption(OrderType.DineIn, "Dine-In"),
            new OrderTypeFilterOption(OrderType.Takeaway, "Takeaway"),
            new OrderTypeFilterOption(OrderType.Delivery, "Delivery"),
        };
        _selectedOrderType = OrderTypeFilters[0];
    }

    public ObservableCollection<ClosedBillRow> Bills { get; } = new();

    public ObservableCollection<PaymentRow> Payments { get; } = new();

    public IReadOnlyList<OrderTypeFilterOption> OrderTypeFilters { get; }

    [ObservableProperty]
    private OrderTypeFilterOption _selectedOrderType;

    [ObservableProperty]
    private DateTime? _selectedDate;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ClosedBillRow? _selectedBill;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail), nameof(DetailTitle), nameof(DetailLines), nameof(DetailTotals))]
    private BillDetailDto? _detail;

    public string SummaryText => Bills.Count == 0
        ? "No closed bills"
        : $"{Bills.Count} bills · {Money.Format(Bills.Where(b => b.Bill.Status == BillStatus.Settled).Sum(b => b.Bill.GrandTotal - b.Bill.RefundedAmount))} taken";

    public bool HasDetail => Detail is not null;

    public string DetailTitle => Detail is null ? string.Empty
        : $"{Detail.InvoiceNumber ?? "Bill " + Detail.BillNumber} · {Detail.SeatingLabel ?? $"Table {Detail.TableCode}"} · Order #{Detail.OrderNumber}";

    public IReadOnlyList<string> DetailLines => Detail?.Items.Select(i => $"{i.Quantity} × {i.DisplayName}   {Money.Format(i.LineSubtotal)}").ToList()
        ?? new List<string>();

    public string DetailTotals => Detail is null ? string.Empty
        : $"Total {Money.Format(Detail.GrandTotal)} · paid {Money.Format(Detail.PaidAmount)}"
          + (Detail.RefundedAmount > 0 ? $" · refunded {Money.Format(Detail.RefundedAmount)}" : string.Empty)
          + (Detail.VoidReason is { } reason ? $" · {reason}" : string.Empty);

    // Client UAT 2026-12-09: Receipt on a completed order (Orders / My Orders history) lands here searched for that order on its day.
    public Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is HotelPOS.Desktop.Modules.Orders.ClosedBillFocus focus)
        {
            _focusing = true;
            try
            {
                SearchText = focus.Search;
                SelectedDate = focus.Day;
            }
            finally
            {
                _focusing = false;
            }
        }

        return RefreshAsync();
    }

    private bool _focusing;

    public void OnNavigatedFrom()
    {
    }

    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var day = SelectedDate is { } date ? DateOnly.FromDateTime(date) : (DateOnly?)null;
            var result = await _billingApi.GetClosedAsync(day, SearchText);
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.IsConnectionFailure ? "Connection unavailable." : result.Message;
                return;
            }

            ErrorMessage = null;
            _allBills = result.Data.Select(bill => new ClosedBillRow(bill)).ToList();
            ApplyOrderTypeFilter();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private Task SearchAsync() => RefreshAsync();

    [RelayCommand]
    private Task TodayAsync()
    {
        SelectedDate = null;
        return RefreshAsync();
    }

    partial void OnSelectedDateChanged(DateTime? value)
    {
        if (!_focusing)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedOrderTypeChanged(OrderTypeFilterOption value)
    {
        if (value is not null)
        {
            ApplyOrderTypeFilter();
        }
    }

    partial void OnSelectedBillChanged(ClosedBillRow? value) => _ = LoadDetailAsync(value?.Bill.Id);

    private void ApplyOrderTypeFilter()
    {
        var keep = SelectedBill?.Bill.Id;
        var type = SelectedOrderType?.Type;
        var filtered = type is { } t
            ? _allBills.Where(b => b.Bill.OrderType == t)
            : _allBills;

        Bills.Clear();
        foreach (var row in filtered)
        {
            Bills.Add(row);
        }

        SelectedBill = Bills.FirstOrDefault(b => b.Bill.Id == keep);
        OnPropertyChanged(nameof(SummaryText));
    }

    [RelayCommand]
    private async Task RefundAsync(PaymentRow? row)
    {
        var detail = Detail;
        if (row is null || detail is null || !row.CanRefund)
        {
            return;
        }

        var amountText = await _dialogs.PromptAsync("Refund",
            $"Amount to refund from {row.Text} (up to {Money.Format(row.Payment.RefundableAmount)}):", "Next");
        if (amountText is null)
        {
            return;
        }

        if (!Money.TryParse(amountText.Length == 0 ? Money.Plain(row.Payment.RefundableAmount) : amountText, out var amount)
            || amount <= 0 || amount > row.Payment.RefundableAmount)
        {
            _notifications.Error($"Enter an amount up to {Money.Format(row.Payment.RefundableAmount)}.");
            return;
        }

        string? reason;
        StockDisposition? disposition = null;
        if (detail.RefundedAmount + amount >= detail.GrandTotal)
        {
            // The whole bill goes back: say why, and what happens to the food.
            var answer = await _dialogs.PromptTwoWayAsync("Refund",
                "Why is the money returned? Then say what happens to the food of this bill.", "Return to kitchen stock", "Waste");
            if (answer is not { } choice)
            {
                return;
            }

            reason = choice.Reason;
            disposition = choice.Second ? StockDisposition.Waste : StockDisposition.Restock;
        }
        else
        {
            reason = await _dialogs.PromptAsync("Refund", "Why is the money returned?", "Refund");
            if (string.IsNullOrWhiteSpace(reason))
            {
                return;
            }
        }

        // Each attempt carries a different approval, so each gets its own key.
        // The approval dialog repeats what was entered, so the manager sees the amount and the reason before signing.
        var result = await Approvals.WithApprovalAsync(_dialogs, _billingApi, ApprovalActions.Refund,
            $"a refund of {Money.Format(amount)} from {row.Text} ({reason.Trim()})", approval => _billingApi.RefundAsync(detail.Id, new RefundRequest
        {
            PaymentId = row.Payment.Id,
            Amount = amount,
            Reason = reason.Trim(),
            Approval = approval,
            RowVersion = detail.RowVersion,
            FoodDisposition = disposition,
        }, Guid.NewGuid()), detail.Id);

        if (result.Success && result.Data is not null)
        {
            _notifications.Success($"Refunded {Money.Format(amount)}.");
            ShowDetail(result.Data);
            await RefreshAsync();
            return;
        }

        if (!Approvals.IsApprovalError(result))
        {
            _notifications.Error(result.IsConnectionFailure
                ? "Could not confirm the refund. Refresh and check the bill before trying again."
                : ApiFailures.Describe(result), result.CorrelationId);
        }
    }

    [RelayCommand]
    private async Task ReprintInvoiceAsync()
    {
        if (Detail is null)
        {
            return;
        }

        var reason = await _dialogs.PromptAsync("Reprint invoice", "Why is the invoice printed again? (recorded in the audit log)", "Reprint");
        if (!string.IsNullOrWhiteSpace(reason))
        {
            await _printer.ReprintAsync(PrintDocumentType.Invoice, Detail.Id, reason.Trim());
        }
    }

    [RelayCommand]
    private async Task ReprintReceiptAsync(PaymentRow? row)
    {
        if (row is null)
        {
            return;
        }

        var reason = await _dialogs.PromptAsync("Reprint receipt", "Why is the receipt printed again? (recorded in the audit log)", "Reprint");
        if (!string.IsNullOrWhiteSpace(reason))
        {
            await _printer.ReprintAsync(PrintDocumentType.Receipt, row.Payment.Id, reason.Trim());
        }
    }

    [RelayCommand]
    private Task PreviewInvoiceAsync() =>
        Detail is null ? Task.CompletedTask : _printer.PreviewAsync(PrintDocumentType.Invoice, Detail.Id, ModuleRegistry.ClosedBills);

    // Phase 14: every printed or PDF copy of the invoice ("Original 12:04 BILLING-01 · Copy 2 12:31 ...").
    [ObservableProperty]
    private string _printHistoryText = string.Empty;

    // The invoice as a PDF: the same document as the printed one, taking the next copy number.
    [RelayCommand]
    private async Task SaveInvoicePdfAsync()
    {
        if (Detail is null)
        {
            return;
        }

        var path = _files.PickSavePath($"invoice-{(Detail.InvoiceNumber ?? "bill-" + Detail.BillNumber).Replace('/', '-')}.pdf", "PDF document|*.pdf");
        if (path is null)
        {
            return;
        }

        var result = await _printApi.DownloadPdfAsync(PrintDocumentType.Invoice, Detail.Id, null);
        if (!result.Success || result.Data is null)
        {
            _notifications.Error(ApiFailures.Describe(result), result.CorrelationId);
            return;
        }

        try
        {
            await System.IO.File.WriteAllBytesAsync(path, result.Data);
            _notifications.Success($"Saved {System.IO.Path.GetFileName(path)}.");
            await LoadHistoryAsync(Detail.Id);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _notifications.Error($"Could not save the file: {ex.Message}");
        }
    }

    public static string DescribeHistory(IReadOnlyList<PrintLogDto> copies) => copies.Count == 0
        ? "Not printed yet"
        : string.Join(" · ", copies.Select(c =>
            $"{(c.CopyNumber == 1 ? "Original" : "Copy " + c.CopyNumber.ToString(CultureInfo.CurrentCulture))} {c.CreatedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)}"
            + $" {(c.Output == PrintOutput.Pdf ? "PDF" : c.DeviceName ?? c.PrinterName ?? string.Empty)}"
            + (c.Result == PrintResult.Failed ? " (did not print)" : string.Empty)).Select(s => s.TrimEnd()));

    private async Task LoadHistoryAsync(int billId)
    {
        var history = await _printApi.GetHistoryAsync(PrintDocumentType.Invoice, billId);
        PrintHistoryText = history.Data is { } copies ? DescribeHistory(copies) : string.Empty;
    }

    private async Task LoadDetailAsync(int? billId)
    {
        if (billId is not { } id)
        {
            ShowDetail(null);
            PrintHistoryText = string.Empty;
            return;
        }

        var result = await _billingApi.GetAsync(id);
        ShowDetail(result.Data);
        await LoadHistoryAsync(id);
    }

    private void ShowDetail(BillDetailDto? detail)
    {
        Detail = detail;
        Payments.Clear();
        foreach (var payment in detail?.Payments ?? Array.Empty<PaymentDto>())
        {
            Payments.Add(new PaymentRow(payment));
        }
    }
}
