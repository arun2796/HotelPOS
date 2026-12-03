using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Printing;

public sealed partial class PrinterProfileEditor : ObservableObject
{
    public PrinterProfileEditor(PrintDocumentType type, PrinterProfile? profile, bool autoPrint, int? stationId = null, string? stationName = null)
    {
        Type = type;
        StationId = stationId;
        StationName = stationName;
        _isEnabled = profile is not null;
        _autoPrint = autoPrint;
        var p = profile ?? new PrinterProfile();
        _kind = p.Kind;
        _printerName = p.PrinterName;
        _host = p.Host;
        _port = p.Port.ToString(CultureInfo.InvariantCulture);
        _paperWidth = p.PaperWidthMm <= 58 ? 58 : 80;
        _copies = Math.Clamp(p.Copies, 1, PrintLimits.MaxCopies);
        _model = p.Model;
        _currencyFallback = p.CurrencyFallback ?? string.Empty;
        _openDrawer = p.OpenDrawer;
        _drawerPin = p.DrawerPin == 1 ? 1 : 0;
    }

    public PrintDocumentType Type { get; }

    // Phase 18 (PRN-008): a station editor is the kitchen printer of one preparation station on this terminal; off = the terminal's kitchen printer.
    public int? StationId { get; }

    public string? StationName { get; }

    public bool IsStationEditor => StationId is not null;

    public bool ShowAutoPrint => StationId is null;

    public string Title => StationName is not null ? $"Kitchen printer · {StationName}" : DocumentPrinter.Label(Type) + (Type == PrintDocumentType.Kot ? " (kitchen)" : string.Empty);

    public string AutoPrintText => Type switch
    {
        PrintDocumentType.Kot => "Print automatically when a ticket is created (kitchen terminals)",
        PrintDocumentType.Invoice => "Print automatically when the invoice is finalized",
        _ => "Print automatically after every payment",
    };

    public IReadOnlyList<PrinterKind> Kinds { get; } = Enum.GetValues<PrinterKind>();

    public IReadOnlyList<PrinterModel> Models { get; } = Enum.GetValues<PrinterModel>();

    public IReadOnlyList<int> PaperWidths { get; } = new[] { 58, 80 };

    public IReadOnlyList<int> CopyOptions { get; } = Enumerable.Range(1, PrintLimits.MaxCopies).ToList();

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _autoPrint;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetwork), nameof(IsSpooled), nameof(IsThermal))]
    private PrinterKind _kind;

    [ObservableProperty]
    private string _printerName;

    [ObservableProperty]
    private string _host;

    [ObservableProperty]
    private string _port;

    [ObservableProperty]
    private int _paperWidth;

    [ObservableProperty]
    private int _copies;

    [ObservableProperty]
    private PrinterModel _model;

    [ObservableProperty]
    private string _currencyFallback;

    // PRN-006: this printer's drawer port is wired to the cash drawer (receipts of cash payments kick it, ESC p).
    [ObservableProperty]
    private bool _openDrawer;

    [ObservableProperty]
    private int _drawerPin;

    public IReadOnlyList<int> DrawerPins { get; } = new[] { 0, 1 };

    // PRN-004: the answer of the last "Check printer" (paper, cover, reachable).
    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private bool _statusFailed;

    [ObservableProperty]
    private bool _isChecking;

    public bool ShowsDrawer => Type != PrintDocumentType.Kot;

    public bool ShowDrawerPin => OpenDrawer && ShowsDrawer;

    partial void OnOpenDrawerChanged(bool value) => OnPropertyChanged(nameof(ShowDrawerPin));

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private string? _testResult;

    // True when the last test page did not come out: the result line turns red.
    [ObservableProperty]
    private bool _testFailed;

    [ObservableProperty]
    private bool _isTesting;

    public bool IsNetwork => Kind == PrinterKind.Network;

    public bool IsSpooled => Kind != PrinterKind.Network;

    public bool IsThermal => Kind != PrinterKind.Windows;

    public PrinterProfile? Build(out string? error)
    {
        error = null;
        if (!IsEnabled)
        {
            return null;
        }

        if (!int.TryParse(Port, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            error = "Enter a port between 1 and 65535 (thermal printers usually use 9100).";
            return null;
        }

        var profile = new PrinterProfile
        {
            Kind = Kind,
            PrinterName = PrinterName.Trim(),
            Host = Host.Trim(),
            Port = port,
            PaperWidthMm = PaperWidth,
            Copies = Math.Clamp(Copies, 1, PrintLimits.MaxCopies),
            Model = Model,
            CurrencyFallback = string.IsNullOrWhiteSpace(CurrencyFallback) ? null : CurrencyFallback.Trim(),
            OpenDrawer = OpenDrawer && IsThermal && ShowsDrawer,
            DrawerPin = DrawerPin == 1 ? 1 : 0,
        };
        if (!PrinterProfiles.IsUsable(profile))
        {
            error = Kind == PrinterKind.Network ? "Enter the printer's network address." : "Choose or type the Windows printer name.";
            return null;
        }

        return profile;
    }
}

public sealed partial class PrinterSettingsViewModel : ViewModelBase, INavigationAware
{
    private readonly IClientSettingsService _settings;
    private readonly IDocumentPrinter _printer;
    private readonly IWindowsPrinterChannel _windows;
    private readonly INotificationService _notifications;

    private readonly IPrinterStatusProbe? _probe;
    private readonly IMenuApi? _menuApi;

    public PrinterSettingsViewModel(IClientSettingsService settings, IDocumentPrinter printer, IWindowsPrinterChannel windows, INotificationService notifications, IPrinterStatusProbe? probe = null, IMenuApi? menuApi = null)
    {
        _menuApi = menuApi;
        _probe = probe;
        _settings = settings;
        _printer = printer;
        _windows = windows;
        _notifications = notifications;
    }

    public ObservableCollection<PrinterProfileEditor> Profiles { get; } = new();

    // Phase 18 (PRN-008): one kitchen printer per preparation station, for the kitchen terminal that prints each station's tickets.
    public ObservableCollection<PrinterProfileEditor> StationProfiles { get; } = new();

    public bool HasStationProfiles => StationProfiles.Count > 0;

    public ObservableCollection<string> InstalledPrinters { get; } = new();

    public string DeviceName => _settings.Current.DeviceName;

    public async Task OnNavigatedToAsync(object? parameter)
    {
        var current = _settings.Current;
        Profiles.Clear();
        foreach (var type in new[] { PrintDocumentType.Kot, PrintDocumentType.Invoice, PrintDocumentType.Receipt })
        {
            Profiles.Add(new PrinterProfileEditor(type, current.Printers.GetValueOrDefault(type), AutoPrintOf(current, type)));
        }

        InstalledPrinters.Clear();
        foreach (var name in _windows.InstalledPrinters())
        {
            InstalledPrinters.Add(name);
        }

        await LoadStationEditorsAsync(current);
    }

    private async Task LoadStationEditorsAsync(ClientSettings current)
    {
        StationProfiles.Clear();
        if (_menuApi is not null)
        {
            try
            {
                var stations = await _menuApi.GetStationsAsync(includeInactive: false);
                if (stations is { Success: true, Data: { } list })
                {
                    foreach (var station in list.OrderBy(s => s.SortOrder))
                    {
                        StationProfiles.Add(new PrinterProfileEditor(PrintDocumentType.Kot, current.KotPrinters.GetValueOrDefault(station.Id), autoPrint: true, station.Id, station.Name));
                    }
                }
            }
            catch (Exception)
            {
                // The stations are optional here: the terminal's own kitchen printer still works.
            }
        }

        OnPropertyChanged(nameof(HasStationProfiles));
    }

    public void OnNavigatedFrom()
    {
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = null;
        var updated = _settings.Current;
        foreach (var editor in Profiles)
        {
            var profile = editor.Build(out var error);
            editor.Error = error;
            if (error is not null)
            {
                ErrorMessage = "Fix the highlighted printer before saving.";
                return;
            }

            if (profile is null)
            {
                updated.Printers.Remove(editor.Type);
            }
            else
            {
                updated.Printers[editor.Type] = profile;
            }

            switch (editor.Type)
            {
                case PrintDocumentType.Kot:
                    updated.AutoPrintKot = editor.AutoPrint;
                    break;
                case PrintDocumentType.Invoice:
                    updated.AutoPrintInvoice = editor.AutoPrint;
                    break;
                default:
                    updated.AutoPrintReceipt = editor.AutoPrint;
                    break;
            }
        }

        foreach (var editor in StationProfiles)
        {
            var profile = editor.Build(out var error);
            editor.Error = error;
            if (error is not null)
            {
                ErrorMessage = "Fix the highlighted printer before saving.";
                return;
            }

            if (profile is null)
            {
                updated.KotPrinters.Remove(editor.StationId!.Value);
            }
            else
            {
                updated.KotPrinters[editor.StationId!.Value] = profile;
            }
        }

        _settings.Save(updated);
        _notifications.Success("Printer settings saved for this terminal.");
    }

    [RelayCommand]
    private async Task TestPrintAsync(PrinterProfileEditor? editor)
    {
        if (editor is null || editor.IsTesting)
        {
            return;
        }

        var profile = editor.Build(out var error);
        editor.Error = error;
        if (profile is null)
        {
            editor.TestFailed = true;
            editor.TestResult = error ?? "Enable the printer first.";
            return;
        }

        editor.IsTesting = true;
        editor.TestFailed = false;
        editor.TestResult = "Printing…";
        try
        {
            await _printer.TestPrintAsync(editor.Type, profile);
            editor.TestResult = $"Test page sent to {profile.Target}.";
            _notifications.Success($"Test page sent to {profile.Target}.");
        }
        catch (PrintException ex)
        {
            editor.TestFailed = true;
            editor.TestResult = ex.Message;
            _notifications.Error($"Test print failed: {ex.Message}");
        }
        finally
        {
            editor.IsTesting = false;
        }
    }

    // PRN-004: connects to the printer and reads its status (paper, cover) without printing anything.
    [RelayCommand]
    private async Task CheckStatusAsync(PrinterProfileEditor? editor)
    {
        if (editor is null || editor.IsChecking || _probe is null)
        {
            return;
        }

        var profile = editor.Build(out var error);
        editor.Error = error;
        if (profile is null)
        {
            editor.StatusFailed = true;
            editor.StatusText = error ?? "Enable the printer first.";
            return;
        }

        editor.IsChecking = true;
        editor.StatusFailed = false;
        editor.StatusText = "Checking…";
        try
        {
            var status = await _probe.ProbeAsync(profile);
            editor.StatusFailed = !status.IsUsable;
            editor.StatusText = $"{profile.Target}: {status.Message}";
        }
        finally
        {
            editor.IsChecking = false;
        }
    }

    private static bool AutoPrintOf(ClientSettings settings, PrintDocumentType type) => type switch
    {
        PrintDocumentType.Kot => settings.AutoPrintKot,
        PrintDocumentType.Invoice => settings.AutoPrintInvoice,
        _ => settings.AutoPrintReceipt,
    };
}
