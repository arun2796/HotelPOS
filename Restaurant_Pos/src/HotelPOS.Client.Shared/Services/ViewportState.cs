using Microsoft.JSInterop;

namespace HotelPOS.Client.Services;

/// <summary>
/// Which layout the window is in (Phase 15, AND-001/002). Phone under 600 CSS px (bottom nav), tablet from 600 (72 px rail),
/// a master-detail split from 720, the two-pane order builder (menu | cart) from 1024. Width 0 means "not measured yet":
/// every flag then answers like a phone, which is also what a host without the viewport script (tests) gets. The matching
/// CSS lives in responsive.css with the same numbers.
/// </summary>
public sealed class ViewportState : IDisposable
{
    public const int TabletMin = 600;
    public const int SplitMin = 720;
    public const int LargeMin = 1024;

    private DotNetObjectReference<ViewportState>? _ref;
    private IJSRuntime? _js;
    private bool _started;

    public int Width { get; private set; }

    public bool IsPhone => Width < TabletMin;

    /// <summary>600 and up: navigation rail instead of the bottom bar.</summary>
    public bool HasRail => Width >= TabletMin;

    /// <summary>720 and up: lists show a detail pane beside them.</summary>
    public bool SplitPane => Width >= SplitMin;

    /// <summary>1024 and up: the order builder shows the menu and the cart side by side.</summary>
    public bool TwoPaneBuilder => Width >= LargeMin;

    public event Action? Changed;

    /// <summary>Starts watching the window width once per session; safe to call from every layout render.</summary>
    public async Task EnsureStartedAsync(IJSRuntime js)
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _js = js;
        try
        {
            _ref = DotNetObjectReference.Create(this);
            Apply(await js.InvokeAsync<int>("hotelposViewport.watch", _ref));
        }
        catch (Exception)
        {
            // No script (tests, an old host): stay on the phone layout.
        }
    }

    [JSInvokable]
    public void OnWidth(int width) => Apply(width);

    /// <summary>Host / test hook: set the width without JS. Raises <see cref="Changed"/> only when a layout flag flips.</summary>
    public void Apply(int width)
    {
        if (width == Width)
        {
            return;
        }

        var before = (SplitPane, TwoPaneBuilder, HasRail);
        Width = width;
        if (before != (SplitPane, TwoPaneBuilder, HasRail))
        {
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        try
        {
            if (_started && _js is not null)
            {
                _ = _js.InvokeVoidAsync("hotelposViewport.unwatch");
            }
        }
        catch (Exception)
        {
            // The page is going away; nothing to tell.
        }

        _ref?.Dispose();
    }
}
