namespace HotelPOS.Client.Services;

// Phase 17 (RT-003/RC2): the safety reload every live page wants. Every 15 s while the hub is not connected (HTTP may still answer) and
// every 60 s while it is, it calls request(), which should be the page's RefreshCoordinator.Request / ScheduleRefresh. A page owns one,
// starts it after its first load and disposes it with the page. Tables and My orders hand-rolled the same timer; TableDetails and
// OrderBuilder can adopt this one without touching their load code.
public sealed class SafetyPoller : IDisposable
{
    private readonly Func<bool> _hubConnected;
    private readonly Action _request;
    private readonly Timer _timer;
    private int _ticks;

    public SafetyPoller(Func<bool> hubConnected, Action request, TimeSpan? period = null)
    {
        _hubConnected = hubConnected;
        _request = request;
        var interval = period ?? TimeSpan.FromSeconds(15);
        _timer = new Timer(_ => Tick(), null, interval, interval);
    }

    // Public for tests: one 15 s step.
    public void Tick()
    {
        _ticks++;
        if (!_hubConnected() || _ticks % 4 == 0)
        {
            _request();
        }
    }

    public void Dispose() => _timer.Dispose();
}
