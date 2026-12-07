using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Billing;

namespace HotelPOS.Desktop.Modules.Billing;

public sealed record QuickTenderOption(string Label, decimal Value);

public sealed record PaymentToSend(PaymentLineViewModel Line, int MethodId, decimal Amount, decimal? Tendered, string? Reference);

/// <summary>
/// D6: one payment button per active configured method (GET /api/payment-methods), in SortOrder, instead of the old
/// hard-wired Cash / Card / UPI. F2 is the cash method; F3, F4… are the rest in order. Split is a fixed button (F9).
/// </summary>
public sealed partial class PaymentMethodButton : ObservableObject
{
    public PaymentMethodButton(PaymentMethodDto method, string hotkey)
    {
        Method = method;
        Hotkey = hotkey;
    }

    public PaymentMethodDto Method { get; }

    /// <summary>"F2".."F8", or empty when the method has no key (more than seven methods).</summary>
    public string Hotkey { get; }

    public string Name => Method.Name;

    // The method list's automation name (else the class name is read out).
    public override string ToString() => $"{Name} ({Hotkey})";

    public bool IsCash => Method.IsCash;

    /// <summary>The icon of the method tile (Resources/Icons.xaml): cash, card, UPI (phone) or wallet; any other method shows the wallet.</summary>
    public string IconKind => IconFor(Method);

    public static string IconFor(PaymentMethodDto method)
    {
        if (method.IsCash)
        {
            return "cash";
        }

        var text = $"{method.Code} {method.Name}";
        if (text.Contains("upi", StringComparison.OrdinalIgnoreCase) || text.Contains("qr", StringComparison.OrdinalIgnoreCase))
        {
            return "upi";
        }

        return text.Contains("card", StringComparison.OrdinalIgnoreCase) || text.Contains("credit", StringComparison.OrdinalIgnoreCase)
            || text.Contains("debit", StringComparison.OrdinalIgnoreCase)
            ? "card"
            : "wallet";
    }

    [ObservableProperty]
    private bool _isSelected;

    public static IReadOnlyList<PaymentMethodButton> Build(IEnumerable<PaymentMethodDto> methods)
    {
        var active = methods.Where(m => m.IsActive).OrderBy(m => m.SortOrder).ThenBy(m => m.Id).ToList();
        var cash = active.FirstOrDefault(m => m.IsCash);
        var buttons = new List<PaymentMethodButton>();
        if (cash is not null)
        {
            buttons.Add(new PaymentMethodButton(cash, "F2"));
        }

        var key = 3;
        foreach (var method in active.Where(m => !ReferenceEquals(m, cash)))
        {
            buttons.Add(new PaymentMethodButton(method, key <= 8 ? $"F{key}" : string.Empty));
            key++;
        }

        return buttons;
    }
}

public sealed partial class PaymentLineViewModel : ObservableObject
{
    public PaymentLineViewModel(PaymentMethodDto method, decimal amount)
    {
        Method = method;
        _amountText = amount > 0 ? Money.Plain(amount) : string.Empty;
    }

    public PaymentMethodDto Method { get; }

    // Kept, with the exact request, until the server answers, so a retry after a lost response cannot charge twice.
    // Any definitive answer is stored by the server under the key, so a changed attempt needs a new one.
    public Guid IdempotencyKey { get; private set; } = Guid.NewGuid();

    public AddPaymentRequest? PendingRequest { get; set; }

    public void RenewKey()
    {
        IdempotencyKey = Guid.NewGuid();
        PendingRequest = null;
    }

    [ObservableProperty]
    private string _amountText;

    [ObservableProperty]
    private string _reference = string.Empty;

    [ObservableProperty]
    private bool _isPaid;

    public decimal Amount => Money.TryParse(AmountText, out var amount) && amount > 0 ? amount : 0m;

    public bool NeedsReference => Method.RequiresReference;
}

public sealed partial class PaymentViewModel : ObservableObject
{
    private string _activeField = nameof(TenderedText);
    private PaymentLineViewModel? _singleLine;

    /// <summary>One method for the whole balance (or a part of it). Cash controls key off <see cref="PaymentMethodDto.IsCash"/>, the reference off <see cref="PaymentMethodDto.RequiresReference"/>.</summary>
    public PaymentViewModel(PaymentMethodDto method, decimal balance, IReadOnlyList<PaymentMethodDto> methods)
        : this(false, method, balance, methods)
    {
    }

    /// <summary>Several methods, each with its own amount and reference, adding up to the balance.</summary>
    public static PaymentViewModel Split(decimal balance, IReadOnlyList<PaymentMethodDto> methods) => new(true, null, balance, methods);

    private PaymentViewModel(bool isSplit, PaymentMethodDto? method, decimal balance, IReadOnlyList<PaymentMethodDto> methods)
    {
        IsSplit = isSplit;
        Balance = balance;
        Methods = methods.Where(m => m.IsActive).ToList();
        Method = isSplit ? null : method;
        _amountText = Money.Plain(balance);
        _activeField = IsCash ? nameof(TenderedText) : nameof(AmountText);
        if (isSplit)
        {
            Lines.CollectionChanged += (_, e) =>
            {
                foreach (PaymentLineViewModel line in e.NewItems ?? Array.Empty<PaymentLineViewModel>())
                {
                    line.PropertyChanged += OnLineChanged;
                }

                Revalidate();
            };
        }

        Revalidate();
    }

    public decimal Balance { get; }

    public IReadOnlyList<PaymentMethodDto> Methods { get; }

    public PaymentMethodDto? Method { get; }

    public ObservableCollection<PaymentLineViewModel> Lines { get; } = new();

    public bool IsSplit { get; }

    public bool IsSingle => !IsSplit;

    public bool IsCash => Method?.IsCash == true;

    public bool NeedsReference => IsSingle && Method?.RequiresReference == true;

    public string Title => IsSplit ? "Split payment" : $"{Method?.Name ?? "Payment"}";

    public string BalanceText => Money.Format(Balance);

    // Exact, then the usual notes a guest hands over: the balance rounded up to 50, 100, 500 and 2000.
    public IReadOnlyList<QuickTenderOption> QuickTenders => new[] { 50m, 100m, 500m, 2000m }
        .Select(step => Math.Ceiling(Balance / step) * step)
        .Where(v => v > Balance)
        .Distinct()
        // Whole rupees read as "₹1,150" so the four small tender buttons stay legible with the ₹ sign.
        .Select(v => new QuickTenderOption(v == decimal.Truncate(v) ? "₹" + v.ToString("#,##0", System.Globalization.CultureInfo.GetCultureInfo("en-IN")) : Money.Format(v), v))
        .Prepend(new QuickTenderOption("Exact", Balance))
        .ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangeText))]
    private string _amountText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangeText))]
    private string _tenderedText = string.Empty;

    [ObservableProperty]
    private string _reference = string.Empty;

    [ObservableProperty]
    private bool _isValid;

    [ObservableProperty]
    private string? _validationMessage;

    public decimal Amount => Money.TryParse(AmountText, out var amount) ? amount : 0m;

    public decimal Tendered => Money.TryParse(TenderedText, out var tendered) ? tendered : Amount;

    public decimal Change => IsCash ? Math.Max(0m, Tendered - Math.Min(Amount, Balance)) : 0m;

    public string ChangeText => Money.Format(Change);

    public decimal Remaining => Balance - Lines.Sum(l => l.Amount);

    public string RemainingText => Money.Format(Remaining);

    public string ActiveField => _activeField;

    public IReadOnlyList<PaymentToSend> BuildPayments() => IsSplit
        ? Lines.Where(l => !l.IsPaid).Select(l => new PaymentToSend(l, l.Method.Id, l.Amount, null, Clean(l.Reference))).ToList()
        : new[] { new PaymentToSend(SingleLine, Method!.Id, Amount, IsCash ? Tendered : null, Clean(Reference)) };

    // The single-method form is sent as one line too, so it carries the same retry key.
    private PaymentLineViewModel SingleLine => _singleLine ??= new PaymentLineViewModel(Method!, 0m);

    [RelayCommand]
    private void AddLine(PaymentMethodDto? method)
    {
        if (method is null || !IsSplit)
        {
            return;
        }

        Lines.Add(new PaymentLineViewModel(method, Math.Max(0m, Remaining)));
    }

    [RelayCommand]
    private void RemoveLine(PaymentLineViewModel? line)
    {
        if (line is { IsPaid: false })
        {
            Lines.Remove(line);
            line.PropertyChanged -= OnLineChanged;
            Revalidate();
        }
    }

    [RelayCommand]
    private void QuickTender(QuickTenderOption? option)
    {
        if (option is null)
        {
            return;
        }

        TenderedText = Money.Plain(option.Value);
        _activeField = nameof(TenderedText);
    }

    [RelayCommand]
    private void Focus(string? field) => _activeField = field == nameof(AmountText) ? nameof(AmountText) : nameof(TenderedText);

    [RelayCommand]
    private void Digit(string? digit)
    {
        if (digit is null)
        {
            return;
        }

        var current = _activeField == nameof(AmountText) ? AmountText : TenderedText;
        var next = current + digit;
        if (next.Length <= 10 && (Money.TryParse(next, out _) || next.EndsWith(CultureDecimalSeparator, StringComparison.Ordinal)))
        {
            SetActive(next);
        }
    }

    [RelayCommand]
    private void Backspace()
    {
        var current = _activeField == nameof(AmountText) ? AmountText : TenderedText;
        if (current.Length > 0)
        {
            SetActive(current[..^1]);
        }
    }

    [RelayCommand]
    private void ClearField() => SetActive(string.Empty);

    partial void OnAmountTextChanged(string value) => Revalidate();

    partial void OnTenderedTextChanged(string value) => Revalidate();

    partial void OnReferenceChanged(string value) => Revalidate();

    private static string CultureDecimalSeparator => System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;

    private void SetActive(string text)
    {
        if (_activeField == nameof(AmountText))
        {
            AmountText = text;
        }
        else
        {
            TenderedText = text;
        }
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e) => Revalidate();

    private void Revalidate()
    {
        ValidationMessage = Validate();
        IsValid = ValidationMessage is null;
        OnPropertyChanged(nameof(Remaining));
        OnPropertyChanged(nameof(RemainingText));
        OnPropertyChanged(nameof(ChangeText));
    }

    private string? Validate()
    {
        if (Balance <= 0)
        {
            return "Nothing is left to pay.";
        }

        if (IsSplit)
        {
            if (Lines.Count == 0)
            {
                return "Add a payment method for each part of the bill.";
            }

            if (Lines.Any(l => l.Amount <= 0))
            {
                return "Enter an amount for every line.";
            }

            if (Lines.FirstOrDefault(l => l.NeedsReference && string.IsNullOrWhiteSpace(l.Reference)) is { } missing)
            {
                return $"Enter the {missing.Method.Name} reference.";
            }

            return Remaining switch
            {
                > 0 => $"{RemainingText} is still unpaid.",
                < 0 => $"The lines are {Money.Format(-Remaining)} more than the balance.",
                _ => null,
            };
        }

        if (Method is null)
        {
            return "This payment method is not set up. Ask an administrator.";
        }

        if (!Money.TryParse(AmountText, out var amount) || amount <= 0)
        {
            return "Enter the amount.";
        }

        if (IsCash)
        {
            // Cash above the balance is only confirmed with the cash received typed in, so the change is a stated figure.
            if (amount > Balance && TenderedText.Length == 0)
            {
                return $"Enter the cash received to give change; the amount is more than the balance of {BalanceText}.";
            }

            if (TenderedText.Length > 0 && (!Money.TryParse(TenderedText, out var tendered) || tendered < amount))
            {
                return "The cash received is less than the amount.";
            }

            return null;
        }

        if (amount > Balance)
        {
            return $"{Method.Name} cannot be more than the balance of {BalanceText}.";
        }

        return NeedsReference && string.IsNullOrWhiteSpace(Reference) ? $"Enter the {Method.Name} reference." : null;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
