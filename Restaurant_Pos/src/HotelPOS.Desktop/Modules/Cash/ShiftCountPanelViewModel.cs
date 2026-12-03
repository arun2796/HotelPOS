using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Cash;

namespace HotelPOS.Desktop.Modules.Cash;

public enum ShiftCountMode
{
    Open,
    Close,
    HandOver,
    ForceClose,
}

public sealed record ForceCloseSummaryContext(
    decimal CashBills,
    decimal OpeningFloat,
    decimal CashExpected,
    decimal UpiExpected,
    decimal CardExpected,
    int SettledBillCount);

// Phase 10 (PAY-005): one non-cash method other than UPI and card (wallet, voucher...) to reconcile at close or handover.
public sealed partial class MethodCountRow : ObservableObject
{
    public MethodCountRow(int paymentMethodId, string method, decimal expected)
    {
        PaymentMethodId = paymentMethodId;
        Method = method;
        Expected = expected;
    }

    public int PaymentMethodId { get; }

    public string Method { get; }

    public decimal Expected { get; }

    public string ExpectedText => DenominationSheetViewModel.FormatInr(Expected);

    [ObservableProperty]
    private string _input = string.Empty;

    public decimal? Amount => decimal.TryParse(Input, NumberStyles.Number, CultureInfo.CurrentCulture, out var v) && v >= 0 ? v : null;
}

public sealed partial class ReasonPillOption : ObservableObject
{
    public ReasonPillOption(string label) => Label = label;

    public string Label { get; }

    [ObservableProperty]
    private bool _isSelected;
}

// The counting dialog: open (the float), close, handover (count and the next cashier) and a manager's force close.
public sealed partial class ShiftCountPanelViewModel : ObservableObject
{
    private readonly Func<ShiftCountPanelViewModel, Task> _submit;
    private readonly Action _cancel;

    public ShiftCountPanelViewModel(
        ShiftCountMode mode,
        DenominationSheetViewModel sheet,
        string subtitle,
        Func<ShiftCountPanelViewModel, Task> submit,
        Action cancel,
        IEnumerable<CashierDto>? cashiers = null,
        ForceCloseSummaryContext? summary = null)
    {
        Mode = mode;
        Sheet = sheet;
        Subtitle = subtitle;
        _submit = submit;
        _cancel = cancel;
        Summary = summary ?? new ForceCloseSummaryContext(
            CashBills: Math.Max(0m, sheet.Expected ?? 0m),
            OpeningFloat: 0m,
            CashExpected: sheet.Expected ?? 0m,
            UpiExpected: 0m,
            CardExpected: 0m,
            SettledBillCount: 0);

        foreach (var cashier in cashiers ?? Array.Empty<CashierDto>())
        {
            Cashiers.Add(cashier);
        }

        ReasonPills = new ReadOnlyCollection<ReasonPillOption>(new[]
        {
            new ReasonPillOption("Manager Override"),
            new ReasonPillOption("Cashier Shift Handover"),
            new ReasonPillOption("Terminal / Network Issue"),
            new ReasonPillOption("Emergency Drawer Close"),
        });

        Sheet.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DenominationSheetViewModel.HasVariance))
            {
                OnPropertyChanged(nameof(NeedsReason));
            }

            if (e.PropertyName is nameof(DenominationSheetViewModel.Total)
                or nameof(DenominationSheetViewModel.TotalInrText)
                or nameof(DenominationSheetViewModel.HasUserInput))
            {
                NotifyCashSummary();
            }
        };
    }

    public ShiftCountMode Mode { get; }

    public DenominationSheetViewModel Sheet { get; }

    public string Subtitle { get; }

    public ForceCloseSummaryContext Summary { get; }

    public ReadOnlyCollection<ReasonPillOption> ReasonPills { get; }

    public bool IsForceClose => Mode == ShiftCountMode.ForceClose;

    public string Title => Mode switch
    {
        ShiftCountMode.Open => "Open shift",
        ShiftCountMode.Close => "Close shift",
        ShiftCountMode.HandOver => "Hand over shift",
        _ => "Force close shift",
    };

    public string ConfirmText => Mode switch
    {
        ShiftCountMode.Open => "OPEN SHIFT",
        ShiftCountMode.Close => "CLOSE SHIFT",
        ShiftCountMode.HandOver => "HAND OVER",
        _ => "FORCE CLOSE",
    };

    public string CountCaption => Mode == ShiftCountMode.Open
        ? "Count the float in the drawer."
        : Sheet.IsBlind ? "Count the drawer. The expected cash is shown after the count (blind count)." : "Count the drawer.";

    public bool IsHandOver => Mode == ShiftCountMode.HandOver;

    public bool ShowNonCashReconciliation => Mode != ShiftCountMode.Open;

    public string CashExpectedText => DenominationSheetViewModel.FormatInr(Summary.CashExpected);

    public string CashBreakdownText => $"Bills {DenominationSheetViewModel.FormatInr(Summary.CashBills)} + float {DenominationSheetViewModel.FormatInr(Summary.OpeningFloat)}";

    public string CashCountedText => Sheet.HasUserInput ? DenominationSheetViewModel.FormatInr(Sheet.Total) : DenominationSheetViewModel.FormatInr(0m);

    public string CashDiffBadgeText => ComputeDifference(Sheet.HasUserInput ? Sheet.Total : null, Summary.CashExpected).Text;

    public string CashDiffTone => ComputeDifference(Sheet.HasUserInput ? Sheet.Total : null, Summary.CashExpected).Tone;

    // Phase 14 (Phase 10 gaps): the other non-cash methods to reconcile, and the shift warnings (bills still in hand).
    public ObservableCollection<MethodCountRow> OtherMethods { get; } = new();

    public ObservableCollection<string> Warnings { get; } = new();

    public bool HasOtherMethods => OtherMethods.Count > 0;

    public bool HasWarnings => Warnings.Count > 0;

    public IReadOnlyList<MethodReconciliationDto> MethodReconciliations =>
        OtherMethods.Where(m => m.Amount is not null).Select(m => new MethodReconciliationDto { PaymentMethodId = m.PaymentMethodId, Amount = m.Amount!.Value }).ToList();

    /// <summary>Fills the extra reconciliation rows and the warnings from the shift report taken when the panel opens.</summary>
    public void SetReport(ShiftReportDto report)
    {
        OtherMethods.Clear();
        foreach (var row in report.Payments.Where(p => !p.IsCash && p.PaymentMethodId > 0
            && !string.Equals(p.MethodCode, PaymentMethodCodes.Upi, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(p.MethodCode, PaymentMethodCodes.Card, StringComparison.OrdinalIgnoreCase)))
        {
            OtherMethods.Add(new MethodCountRow(row.PaymentMethodId, row.Method, row.Net));
        }

        Warnings.Clear();
        foreach (var warning in report.Warnings)
        {
            Warnings.Add(warning.Message);
        }

        OnPropertyChanged(nameof(HasOtherMethods));
        OnPropertyChanged(nameof(HasWarnings));
    }

    public string UpiExpectedText => DenominationSheetViewModel.FormatInr(Summary.UpiExpected);

    public string UpiEnteredText => UpiReconciledAmount is { } u ? DenominationSheetViewModel.FormatInr(u) : "Pending";

    public string UpiDiffBadgeText => ComputeDifference(UpiReconciledAmount, Summary.UpiExpected).Text;

    public string UpiDiffTone => ComputeDifference(UpiReconciledAmount, Summary.UpiExpected).Tone;

    public string CardExpectedText => DenominationSheetViewModel.FormatInr(Summary.CardExpected);

    public string CardEnteredText => CardReconciledAmount is { } c ? DenominationSheetViewModel.FormatInr(c) : "Pending";

    public string CardDiffBadgeText => ComputeDifference(CardReconciledAmount, Summary.CardExpected).Text;

    public string CardDiffTone => ComputeDifference(CardReconciledAmount, Summary.CardExpected).Tone;

    public decimal TotalBillSales => Summary.CashBills + Summary.UpiExpected + Summary.CardExpected;

    public string TotalBillSalesText => DenominationSheetViewModel.FormatInr(TotalBillSales);

    public string TotalSalesBreakdownText => $"Cash {DenominationSheetViewModel.FormatInr(Summary.CashBills)} · UPI {DenominationSheetViewModel.FormatInr(Summary.UpiExpected)} · Card {DenominationSheetViewModel.FormatInr(Summary.CardExpected)}";

    public string SettledBillCountText => $"{Summary.SettledBillCount} settled {(Summary.SettledBillCount == 1 ? "bill" : "bills")}";

    public ObservableCollection<CashierDto> Cashiers { get; } = new();

    [ObservableProperty]
    private CashierDto? _selectedCashier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpiReconciledAmount), nameof(UpiEnteredText), nameof(UpiDiffBadgeText), nameof(UpiDiffTone))]
    private string _upiReconciledInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardReconciledAmount), nameof(CardEnteredText), nameof(CardDiffBadgeText), nameof(CardDiffTone))]
    private string _cardReconciledInput = string.Empty;

    public decimal? UpiReconciledAmount => TryMoney(UpiReconciledInput);

    public decimal? CardReconciledAmount => TryMoney(CardReconciledInput);

    private static decimal? TryMoney(string? text) =>
        decimal.TryParse(text?.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var val) && val >= 0
            ? val
            : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirm), nameof(ShowEnterReasonHint))]
    private string _reason = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsReason))]
    private bool _reasonRequested;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirm))]
    private bool _isBusy;

    // A force close always needs one; a count needs one when it differs (with a blind count, once the server says so).
    public bool NeedsReason => Mode == ShiftCountMode.ForceClose || (Mode != ShiftCountMode.Open && (Sheet.HasVariance || ReasonRequested));

    public string ReasonLabel => Mode == ShiftCountMode.ForceClose ? "Reason for force close" : "Reason for the difference";

    public bool CanConfirm => !IsBusy && (!IsForceClose || !string.IsNullOrWhiteSpace(Reason));

    public bool ShowEnterReasonHint => IsForceClose && string.IsNullOrWhiteSpace(Reason);

    partial void OnReasonChanged(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        foreach (var pill in ReasonPills)
        {
            pill.IsSelected = string.Equals(pill.Label, trimmed, StringComparison.Ordinal);
        }
    }

    private void NotifyCashSummary()
    {
        OnPropertyChanged(nameof(CashCountedText));
        OnPropertyChanged(nameof(CashDiffBadgeText));
        OnPropertyChanged(nameof(CashDiffTone));
    }

    private static (string Text, string Tone) ComputeDifference(decimal? counted, decimal expected)
    {
        if (counted is null)
        {
            return ("Pending", "Pending");
        }

        var diff = decimal.Round(counted.Value - expected, 2);
        return diff switch
        {
            0m => ("Matched ₹0.00", "Matched"),
            < 0m => ($"Short {DenominationSheetViewModel.FormatInr(-diff)}", "Short"),
            _ => ($"Excess {DenominationSheetViewModel.FormatInr(diff)}", "Excess"),
        };
    }

    [RelayCommand]
    private void MatchUpiExpected() => UpiReconciledInput = Summary.UpiExpected.ToString("0.00", CultureInfo.CurrentCulture);

    [RelayCommand]
    private void MatchCardExpected() => CardReconciledInput = Summary.CardExpected.ToString("0.00", CultureInfo.CurrentCulture);

    [RelayCommand]
    private void SelectReason(ReasonPillOption? option)
    {
        if (option is not null)
        {
            Reason = option.Label;
        }
    }

    [RelayCommand]
    private void ClearAll()
    {
        Sheet.ClearCommand.Execute(null);
        UpiReconciledInput = string.Empty;
        CardReconciledInput = string.Empty;
        Reason = string.Empty;
        ErrorMessage = null;
        NotifyCashSummary();
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsHandOver && SelectedCashier is null)
        {
            ErrorMessage = "Choose the cashier who takes over.";
            return;
        }

        if (NeedsReason && string.IsNullOrWhiteSpace(Reason))
        {
            ErrorMessage = Mode == ShiftCountMode.ForceClose ? "Enter the reason for the force close." : "Enter the reason for the difference.";
            return;
        }

        ErrorMessage = null;
        IsBusy = true;
        try
        {
            await _submit(this);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => _cancel();
}
