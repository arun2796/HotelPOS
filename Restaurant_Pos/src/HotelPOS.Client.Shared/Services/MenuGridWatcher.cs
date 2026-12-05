using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace HotelPOS.Client.Services;

/// <summary>What the menu grid's CSS draws: cards per row and the height of one row of cards (without the gap).</summary>
public sealed record MenuGridLayout(int Columns, int RowHeight)
{
    public static MenuGridLayout Default { get; } = new(MenuGridWatcher.DefaultColumns, MenuGridWatcher.DefaultRowHeight);

    /// <summary>A measured layout with nonsense values (0 columns, a 0 px row) falls back to the default ones.</summary>
    public MenuGridLayout Sanitised() => new(Math.Max(1, Columns), RowHeight >= 40 ? RowHeight : MenuGridWatcher.DefaultRowHeight);
}

/// <summary>
/// Tells the order builder how many dish cards fit in one row of the menu grid, and how tall that row is (menugrid.js,
/// ResizeObserver, read from the grid's CSS: --menu-card-min, --menu-row-px), so the page can chunk the dishes into fixed-height rows
/// and let <c>Virtualize</c> build only the rows near the viewport. Phones draw compact list rows, tablets picture cards; the row
/// height therefore comes from the CSS, never from a constant that could drift from it. A host without the script (tests, an old
/// web view) keeps <see cref="MenuGridLayout.Default"/>.
/// </summary>
public sealed class MenuGridWatcher : IDisposable
{
    public const int DefaultColumns = 2;

    /// <summary>= --menu-row-px of the picture cards in waiter.css.</summary>
    public const int DefaultRowHeight = 176;

    private readonly IJSRuntime _js;
    private readonly Action<MenuGridLayout> _onLayout;
    private DotNetObjectReference<MenuGridWatcher>? _ref;
    private ElementReference _element;

    public MenuGridWatcher(IJSRuntime js, Action<MenuGridLayout> onLayout)
    {
        _js = js;
        _onLayout = onLayout;
    }

    public bool Started { get; private set; }

    /// <summary>Starts watching the grid element; returns the first measured layout (or the default).</summary>
    public async Task<MenuGridLayout> StartAsync(ElementReference element)
    {
        Started = true;
        _element = element;
        try
        {
            _ref = DotNetObjectReference.Create(this);
            var measured = await _js.InvokeAsync<MenuGridLayout?>("hotelposMenuGrid.watch", element, _ref);
            // An answer without values (as an int 0 used to be) sanitises to one column of default-height rows, as before.
            return (measured ?? new MenuGridLayout(0, 0)).Sanitised();
        }
        catch (Exception)
        {
            return MenuGridLayout.Default;
        }
    }

    [JSInvokable]
    public void OnLayout(int columns, int rowHeight) => _onLayout(new MenuGridLayout(columns, rowHeight).Sanitised());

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
