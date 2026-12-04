namespace HotelPOS.Client.Services;

/// <summary>
/// One closable layer on the hardware Back stack for a component that opens and closes a pop-up by itself (the kitchen
/// overflow menu, the notification drop-down). Call <see cref="Sync"/> with the open flag after every change; the host
/// asks <see cref="ShellState.HandleBackAsync"/> before it walks the page history (AND-007 / AND-006 follow-up).
/// A host without <see cref="ShellState"/> (a unit test) simply has no Back to handle.
/// </summary>
public sealed class BackLayer : IDisposable
{
    private readonly IServiceProvider _services;
    private readonly Func<Task> _close;
    private IDisposable? _entry;

    /// <param name="close">Closes the layer; it must run on the component's dispatcher (wrap it in InvokeAsync).</param>
    public BackLayer(IServiceProvider services, Func<Task> close)
    {
        _services = services;
        _close = close;
    }

    public void Sync(bool open)
    {
        if (open && _entry is null)
        {
            _entry = _services.GetService(typeof(ShellState)) is ShellState shell
                ? shell.PushBack(() =>
                {
                    _entry = null;
                    return _close();
                })
                : null;
        }
        else if (!open && _entry is not null)
        {
            _entry.Dispose();
            _entry = null;
        }
    }

    public void Dispose()
    {
        _entry?.Dispose();
        _entry = null;
    }
}
