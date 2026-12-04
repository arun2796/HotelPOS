using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Realtime;

namespace HotelPOS.Desktop.Shell;

public sealed partial class StatusBarViewModel : ObservableObject, IDisposable
{
    private readonly IRealtimeClient _realtime;
    private readonly IClientSettingsService _settings;
    private readonly IPrintQueue _printQueue;
    private readonly IPrintFailureTracker? _failures;

    public StatusBarViewModel(IRealtimeClient realtime, IClientSettingsService settings, IPrintQueue printQueue, IPrintFailureTracker? failures = null)
    {
        _realtime = realtime;
        _settings = settings;
        _printQueue = printQueue;
        _failures = failures;
        _status = realtime.Status;
        _realtime.StatusChanged += OnStatusChanged;
        _printQueue.Changed += OnPrintQueueChanged;
        if (_failures is not null)
        {
            _failures.Changed += OnPrintQueueChanged;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsOnline), nameof(ConnectionDisplay))]
    private ConnectionStatus _status;

    [ObservableProperty]
    private DateTime? _lastConnectedAt;

    public string StatusText => Status switch
    {
        ConnectionStatus.Connected => "Connected",
        ConnectionStatus.Connecting => "Connecting…",
        ConnectionStatus.Reconnecting => "Reconnecting…",
        _ => "Disconnected",
    };

    public bool IsOnline => Status == ConnectionStatus.Connected;

    /// <summary>The connection as a status badge (tone, icon, label), from the single status map.</summary>
    public StatusDisplay ConnectionDisplay => Status switch
    {
        ConnectionStatus.Connected => StatusPresentation.Connected,
        ConnectionStatus.Connecting => StatusPresentation.Connecting,
        ConnectionStatus.Reconnecting => StatusPresentation.Reconnecting,
        _ => StatusPresentation.Offline,
    };

    public string ServerAddress => _settings.Current.ApiBaseUrl;

    public string DeviceName => _settings.Current.DeviceName;

    public string Version => "v" + AppInfo.Version;

    // PRN-007: the queue's failed jobs plus the server-logged failures this session no longer holds (after a restart).
    public int FailedPrintCount => _printQueue.FailedCount + (_failures?.ServerOnlyCount ?? 0);

    // PRN-003: printers that failed several jobs in a row and are being skipped for a moment.
    public int OfflinePrinterCount => _printQueue.Printers?.Count(p => p.IsOffline) ?? 0;

    public bool HasOfflinePrinters => OfflinePrinterCount > 0;

    public string OfflinePrinterText => OfflinePrinterCount == 1 ? "1 printer offline" : $"{OfflinePrinterCount} printers offline";

    public bool HasFailedPrints => FailedPrintCount > 0;

    public string FailedPrintText => FailedPrintCount == 1 ? "1 print failed" : $"{FailedPrintCount} prints failed";

    public void Dispose()
    {
        _realtime.StatusChanged -= OnStatusChanged;
        _printQueue.Changed -= OnPrintQueueChanged;
        if (_failures is not null)
        {
            _failures.Changed -= OnPrintQueueChanged;
        }
    }

    [RelayCommand]
    private void RetryPrints()
    {
        _printQueue.RetryAll();
        if (_failures is not null)
        {
            _ = _failures.RetryServerOnlyAsync();
        }
    }

    [RelayCommand]
    private void DiscardPrints() => _printQueue.DiscardAll();

    private void OnStatusChanged(object? sender, ConnectionStatus status)
    {
        Status = status;
        if (status == ConnectionStatus.Connected)
        {
            LastConnectedAt = DateTime.Now;
        }
    }

    private void OnPrintQueueChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(FailedPrintCount));
        OnPropertyChanged(nameof(HasFailedPrints));
        OnPropertyChanged(nameof(FailedPrintText));
        OnPropertyChanged(nameof(OfflinePrinterCount));
        OnPropertyChanged(nameof(HasOfflinePrinters));
        OnPropertyChanged(nameof(OfflinePrinterText));
    }
}
