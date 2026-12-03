using System.Globalization;
using HotelPOS.Contracts.Admin;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Shell;

// What the shell does once the hub is back: refresh the page on screen (the billing queue is an IRefreshable page,
// so it is covered when open), reload shell-level data, and leave one bell entry marking the gap. MenuCache and
// ShiftBar subscribe to Reconnected themselves.
public sealed class ReconnectCoordinator : IDisposable
{
    public const string NoticePrefix = "Reconnected — refreshed at ";

    private readonly IRealtimeClient _realtime;
    private readonly NoticeCenter _notices;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<object?> _currentPage;
    private readonly Func<Task> _reloadShellData;
    private readonly Func<DateTime> _now;
    private NoticeItem? _last;
    private readonly Timer _safety;
    private int _safetyTicks;

    public ReconnectCoordinator(
        IRealtimeClient realtime,
        NoticeCenter notices,
        IUiDispatcher dispatcher,
        Func<object?> currentPage,
        Func<Task> reloadShellData,
        Func<DateTime>? now = null)
    {
        _realtime = realtime;
        _notices = notices;
        _dispatcher = dispatcher;
        _currentPage = currentPage;
        _reloadShellData = reloadShellData;
        _now = now ?? (() => DateTime.Now);
        _realtime.Reconnected += OnReconnected;
        _safety = new Timer(_ => _dispatcher.Post(SafetyTick), null, SafetyInterval, SafetyInterval);
    }

    // Phase 17: 15 s while the hub is down (HTTP may still work), 60 s while it is up.
    public static readonly TimeSpan SafetyInterval = TimeSpan.FromSeconds(15);

    public void Dispose()
    {
        _realtime.Reconnected -= OnReconnected;
        _safety.Dispose();
    }

    private void SafetyTick()
    {
        _safetyTicks++;
        if (_currentPage() is ISafetyPolled page && (_realtime.Status != ConnectionStatus.Connected || _safetyTicks % 4 == 0))
        {
            _ = RefreshPageAsync(page);
        }
    }

    // One failing page must never become an unobserved exception on the UI thread.
    private static async Task RefreshPageAsync(IRefreshable page)
    {
        try
        {
            await page.RefreshAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine("Reconnect refresh failed: " + ex.Message);
        }
    }

    private void OnReconnected(object? sender, EventArgs e)
    {
        _ = _reloadShellData();
        if (_currentPage() is IRefreshable refreshable)
        {
            _ = RefreshPageAsync(refreshable);
        }

        // Phase 17 (RT-006): a sequence gap reloads like a reconnect but nothing was disconnected, so no bell entry.
        if (e is RealtimeResyncEventArgs)
        {
            return;
        }

        var at = _now();
        _dispatcher.Post(() =>
        {
            // One entry only: a repeat replaces the earlier one instead of stacking.
            if (_last is not null && _notices.Items.Remove(_last) && _notices.UnreadCount > 0)
            {
                _notices.UnreadCount--;
            }

            _last = new NoticeItem(NoticePrefix + at.ToString("HH:mm", CultureInfo.CurrentCulture), null, NoticeLevel.Info, at);
            _notices.Add(_last);
        });
    }
}
