namespace HotelPOS.Contracts.Realtime;

// Phase 17 (RT-003/RT-004): one per live page. Every hub event, reconnect and safety tick calls Request(); the
// coordinator coalesces a burst (default 250 ms), runs the page's reload once at a time (single-flight) and, when a
// request arrived while a reload was running, runs exactly one more afterwards (trailing refresh), so an event that
// lands after the in-flight GET read is never lost and ten events never cost ten GETs.
//
// The loop starts on the caller's context (the UI thread / Blazor renderer) and resumes there, so the reload may
// touch bound collections exactly as the old direct calls did.
public sealed class RefreshCoordinator : IDisposable
{
    public static readonly TimeSpan DefaultCoalesce = TimeSpan.FromMilliseconds(250);

    private readonly Func<Task> _refresh;
    private readonly TimeSpan _coalesce;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<Exception>? _onError;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposed = new();
    private bool _running;
    private bool _dirty;
    private TaskCompletionSource _idle = Completed();

    public RefreshCoordinator(
        Func<Task> refresh,
        TimeSpan? coalesce = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Action<Exception>? onError = null)
    {
        _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
        _coalesce = coalesce ?? DefaultCoalesce;
        _delay = delay ?? Task.Delay;
        _onError = onError;
    }

    // How many reloads actually ran (diagnostics and tests).
    public int RunCount { get; private set; }

    public bool IsBusy
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    // Asks for a reload. Returns at once; the returned task completes when the coordinator is idle again
    // (including the trailing run), for callers such as the Reconnected handler that must await the result.
    public Task Request()
    {
        lock (_gate)
        {
            if (_disposed.IsCancellationRequested)
            {
                return Task.CompletedTask;
            }

            _dirty = true;
            if (_running)
            {
                return _idle.Task;
            }

            _running = true;
            _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        var idle = _idle.Task;
        _ = LoopAsync();
        return idle;
    }

    public void Dispose()
    {
        _disposed.Cancel();
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            var cancelled = false;
            try
            {
                await _delay(_coalesce, _disposed.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            TaskCompletionSource? finished = null;
            lock (_gate)
            {
                // Leaving and clearing _running happen under one lock hold, so a Request() can never slip in between.
                if (cancelled || !_dirty || _disposed.IsCancellationRequested)
                {
                    _running = false;
                    finished = _idle;
                }
                else
                {
                    _dirty = false;
                }
            }

            if (finished is not null)
            {
                finished.TrySetResult();
                return;
            }

            try
            {
                RunCount++;
                await _refresh();
            }
            catch (Exception ex)
            {
                _onError?.Invoke(ex);
            }
        }
    }

    private static TaskCompletionSource Completed()
    {
        var tcs = new TaskCompletionSource();
        tcs.SetResult();
        return tcs;
    }
}
