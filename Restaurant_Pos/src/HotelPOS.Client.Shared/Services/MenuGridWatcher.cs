using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace HotelPOS.Client.Services;

/// <summary>
/// Tells the order builder how many dish cards fit in one row of the menu grid (menugrid.js, ResizeObserver), so the page can
/// chunk the dishes into fixed-height rows and let <c>Virtualize</c> build only the rows near the viewport. A host without the
/// script (tests, an old web view) keeps <see cref="DefaultColumns"/>.
/// </summary>
public sealed class MenuGridWatcher : IDisposable
{
    public const int DefaultColumns = 2;

    private readonly IJSRuntime _js;
    private readonly Action<int> _onColumns;
    private DotNetObjectReference<MenuGridWatcher>? _ref;
    private ElementReference _element;

    public MenuGridWatcher(IJSRuntime js, Action<int> onColumns)
    {
        _js = js;
        _onColumns = onColumns;
    }

    public bool Started { get; private set; }

    /// <summary>Starts watching the grid element; returns the first measured column count (or the default).</summary>
    public async Task<int> StartAsync(ElementReference element)
    {
        Started = true;
        _element = element;
        try
        {
            _ref = DotNetObjectReference.Create(this);
            return Math.Max(1, await _js.InvokeAsync<int>("hotelposMenuGrid.watch", element, _ref));
        }
        catch (Exception)
        {
            return DefaultColumns;
        }
    }

    [JSInvokable]
    public void OnColumns(int columns) => _onColumns(Math.Max(1, columns));

    public void Dispose()
    {
        try
        {
            if (Started)
            {
                _ = _js.InvokeVoidAsync("hotelposMenuGrid.unwatch", _element);
            }
        }
        catch (Exception)
        {
            // The page is going away; nothing to tell.
        }

        _ref?.Dispose();
    }
}
