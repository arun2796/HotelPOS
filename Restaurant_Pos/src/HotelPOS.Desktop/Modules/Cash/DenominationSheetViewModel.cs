using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Enums;
using HotelPOS.Desktop.Modules.Billing;

namespace HotelPOS.Desktop.Modules.Cash;

public sealed partial class DenominationRowViewModel : ObservableObject
{
    public DenominationRowViewModel(DenominationDto denomination, Action changed, Action? edited = null)
    {
        Denomination = denomination;
        _changed = changed;
        _edited = edited;
    }

    private readonly Action _changed;
    private readonly Action? _edited;

    public DenominationDto Denomination { get; }

    public string Label => Denomination.Label;

    public bool IsCoin => Denomination.Kind == DenominationKind.Coin;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuantityText), nameof(AmountText), nameof(AmountInrText), nameof(Amount))]
    private int _quantity;

    // Typed on the keyboard or the touch keypad; non-digits are stripped and empty means zero.
    public string QuantityText
    {
        get => Quantity.ToString(CultureInfo.CurrentCulture);
        set
        {
            _edited?.Invoke();
            var digits = string.IsNullOrEmpty(value) ? string.Empty : new string(value.Where(char.IsDigit).ToArray());
            var next = int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var q)
                ? Math.Clamp(q, 0, CashLimits.MaxQuantity)
                : 0;
            if (Quantity == next)
            {
                OnPropertyChanged(nameof(QuantityText));
                return;
            }
            Quantity = next;
        }
    }

    // Display only: the server computes the count again from the quantities.
    public decimal Amount => Denomination.Value * Quantity;

    public string AmountText => Money.Format(Amount);

    public string AmountInrText => DenominationSheetViewModel.FormatInr(Amount);

    partial void OnQuantityChanged(int value) => _changed();

    [RelayCommand]
    private void Increment()
    {
        _edited?.Invoke();
        Quantity = Math.Min(CashLimits.MaxQuantity, Quantity + 1);
    }

    [RelayCommand]
    private void Decrement()
    {
        _edited?.Invoke();
        Quantity = Math.Max(0, Quantity - 1);
    }
}

// The counting sheet of open, close, handover and force close: one row per active note and coin, a live total and,
// unless a blind count hides it, the expected cash and the difference.
public sealed partial class DenominationSheetViewModel : ObservableObject
{
    private static readonly CultureInfo InCulture = CultureInfo.GetCultureInfo("en-IN");

    public static string FormatInr(decimal amount) => "₹" + amount.ToString("#,##0.00", InCulture);

    public DenominationSheetViewModel(IEnumerable<DenominationDto> denominations, decimal? expected = null, bool blind = false)
    {
        Expected = expected;
        IsBlind = blind;
        // Exclude obsolete ₹2000 note from UI, state and submitted payload.
        foreach (var denomination in denominations.Where(d => d.IsActive && d.Value != 2000m).OrderBy(d => d.SortOrder).ThenByDescending(d => d.Value))
        {
            var row = new DenominationRowViewModel(denomination, Recalculate, MarkEdited);
            (row.IsCoin ? Coins : Notes).Add(row);
        }
    }

    public ObservableCollection<DenominationRowViewModel> Notes { get; } = new();

    public ObservableCollection<DenominationRowViewModel> Coins { get; } = new();

    public IEnumerable<DenominationRowViewModel> Rows => Notes.Concat(Coins);

    public decimal? Expected { get; }

    public bool IsBlind { get; }

    public bool ShowsExpected => Expected is not null && !IsBlind;

    public bool HasUserInput { get; private set; }

    public decimal NotesTotal => Notes.Sum(r => r.Amount);

    public string NotesTotalInrText => FormatInr(NotesTotal);

    public decimal CoinsTotal => Coins.Sum(r => r.Amount);

    public string CoinsTotalInrText => FormatInr(CoinsTotal);

    public decimal Total => Rows.Sum(r => r.Amount);

    public string TotalText => Money.Format(Total);

    public string TotalInrText => FormatInr(Total);

    public string ExpectedText => Expected is { } e ? Money.Format(e) : "—";

    public decimal? Variance => ShowsExpected ? Total - Expected : null;

    public string VarianceText => Variance switch
    {
        null => string.Empty,
        0m => "Matches the expected cash",
        < 0m => $"Short by {Money.Format(-Variance.Value)}",
        _ => $"Over by {Money.Format(Variance.Value)}",
    };

    public bool HasVariance => Variance is { } v && v != 0m;

    public IReadOnlyList<DenominationCountDto> ToCounts() =>
        Rows.Where(r => r.Quantity > 0).Select(r => new DenominationCountDto { DenominationId = r.Denomination.Id, Quantity = r.Quantity }).ToList();

    public void Fill(IEnumerable<CountedDenominationDto> counts)
    {
        HasUserInput = true;
        foreach (var count in counts)
        {
            if (Rows.FirstOrDefault(r => r.Denomination.Id == count.DenominationId) is { } row)
            {
                row.Quantity = count.Quantity;
            }
        }
        OnPropertyChanged(nameof(HasUserInput));
    }

    [RelayCommand]
    private void Clear()
    {
        foreach (var row in Rows)
        {
            row.Quantity = 0;
        }
        HasUserInput = false;
        OnPropertyChanged(nameof(HasUserInput));
    }

    private void MarkEdited()
    {
        if (!HasUserInput)
        {
            HasUserInput = true;
            OnPropertyChanged(nameof(HasUserInput));
        }
    }

    private void Recalculate()
    {
        if (Total > 0m && !HasUserInput)
        {
            HasUserInput = true;
            OnPropertyChanged(nameof(HasUserInput));
        }

        OnPropertyChanged(nameof(NotesTotal));
        OnPropertyChanged(nameof(NotesTotalInrText));
        OnPropertyChanged(nameof(CoinsTotal));
        OnPropertyChanged(nameof(CoinsTotalInrText));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(TotalInrText));
        OnPropertyChanged(nameof(Variance));
        OnPropertyChanged(nameof(VarianceText));
        OnPropertyChanged(nameof(HasVariance));
    }
}
