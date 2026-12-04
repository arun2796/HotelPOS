namespace HotelPOS.Client.Services;

/// <summary>
/// Title and subtitle shown in the top bar; pages set it when they open. A page with a parent (order builder, table
/// details) also names where its back button goes, and any page can ask the shell to open the More sheet (Phase 21 W1).
/// </summary>
public sealed class ShellState
{
    public string Title { get; private set; } = "HotelPOS";

    public string? Subtitle { get; private set; }

    /// <summary>Relative route of the header's back button; null hides it (the five top-level tabs).</summary>
    public string? BackHref { get; private set; }

    public event Action? Changed;

    /// <summary>The shell the user was last in (AND-006): neutral pages such as Settings keep that chrome.</summary>
    public ShellMode LastMode { get; set; }

    /// <summary>Raised when a page wants the shell's More sheet (notifications, settings, profile) opened.</summary>
    public event Action? MoreRequested;

    public void Set(string title, string? subtitle = null, string? backHref = null)
    {
        Title = title;
        Subtitle = subtitle;
        BackHref = backHref;
        Changed?.Invoke();
    }

    public void OpenMore() => MoreRequested?.Invoke();

    // ---- Back stack (AND-007): every open sheet / drawer registers a "close me" callback; the Android host asks
    // HandleBackAsync() before it walks the web view history, so hardware Back closes the top sheet first. ----
    private readonly object _backGate = new();
    private readonly List<BackEntry> _back = new();

    /// <summary>How many sheets or drawers are open right now (read from the Android UI thread).</summary>
    public int BackDepth
    {
        get
        {
            lock (_backGate)
            {
                return _back.Count;
            }
        }
    }

    /// <summary>Registers a closable layer; dispose the result when the layer closes by itself.</summary>
    public IDisposable PushBack(Func<Task> close)
    {
        var entry = new BackEntry(this, close);
        lock (_backGate)
        {
            _back.Add(entry);
        }

        return entry;
    }

    /// <summary>
    /// Closes the top layer. The entry is removed first, so a layer whose close callback does nothing can never trap the
    /// Back button. Returns false when nothing was open (the host then goes back through the page history).
    /// </summary>
    public async Task<bool> HandleBackAsync()
    {
        BackEntry? top;
        lock (_backGate)
        {
            top = _back.Count == 0 ? null : _back[^1];
            if (top is not null)
            {
                _back.RemoveAt(_back.Count - 1);
            }
        }

        if (top is null)
        {
            return false;
        }

        await top.Close();
        return true;
    }

    private void Remove(BackEntry entry)
    {
        lock (_backGate)
        {
            _back.Remove(entry);
        }
    }

    private sealed class BackEntry : IDisposable
    {
        private readonly ShellState _owner;

        public BackEntry(ShellState owner, Func<Task> close)
        {
            _owner = owner;
            Close = close;
        }

        public Func<Task> Close { get; }

        public void Dispose() => _owner.Remove(this);
    }
}

public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record ToastItem(int Id, ToastKind Kind, string Text, string? ActionLabel = null, Action? Action = null);

/// <summary>
/// Short notices at the bottom of the screen; they go away by themselves. Expiry is a plain delayed task, never a
/// SynchronizationContext scheduler: Blazor WebAssembly has no context (TaskScheduler.FromCurrentSynchronizationContext
/// throws there and aborted every caller), and in the Android host the delay can finish on a pool thread, so the list
/// is locked and the Toasts component re-renders through InvokeAsync.
/// </summary>
public sealed class ToastService
{
    private readonly object _gate = new();
    private readonly List<ToastItem> _items = new();
    private int _nextId;

    public IReadOnlyList<ToastItem> Items
    {
        get
        {
            lock (_gate)
            {
                return _items.ToArray();
            }
        }
    }

    /// <summary>Tests shorten every lifetime with this; null keeps the per-kind defaults.</summary>
    internal TimeSpan? LifetimeOverride { get; init; }

    public event Action? Changed;

    public void Info(string text) => Add(ToastKind.Info, text, TimeSpan.FromSeconds(4));

    public void Success(string text) => Add(ToastKind.Success, text, TimeSpan.FromSeconds(3));

    public void Warning(string text) => Add(ToastKind.Warning, text, TimeSpan.FromSeconds(6));

    public void Error(string text) => Add(ToastKind.Error, text, TimeSpan.FromSeconds(6));

    public void Dismiss(int id)
    {
        bool removed;
        lock (_gate)
        {
            removed = _items.RemoveAll(t => t.Id == id) > 0;
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>A notice with one action button (e.g. Undo); pressing it runs the action and dismisses the toast.</summary>
    public void WithAction(ToastKind kind, string text, string actionLabel, Action action) => Add(kind, text, TimeSpan.FromSeconds(6), actionLabel, action);

    private void Add(ToastKind kind, string text, TimeSpan lifetime, string? actionLabel = null, Action? action = null)
    {
        ToastItem item;
        lock (_gate)
        {
            item = new ToastItem(++_nextId, kind, text, actionLabel, action);
            _items.Add(item);
        }

        Changed?.Invoke();
        _ = ExpireAsync(item.Id, LifetimeOverride ?? lifetime);
    }

    private async Task ExpireAsync(int id, TimeSpan lifetime)
    {
        await Task.Delay(lifetime).ConfigureAwait(false);
        Dismiss(id);
    }
}
