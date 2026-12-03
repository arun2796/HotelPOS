using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HotelPOS.Desktop.Controls;

/// <summary>
/// UIX-009 (second half): a side editor that sits in its own column next to a list becomes an overlay drawer when the page is narrower
/// than <see cref="OverlayBelowWidth"/> DIP, so the list keeps the whole width instead of scrolling sideways. Put
/// <c>controls:EditorDrawer.Enabled="True"</c> on the editor element (a child of a two-column grid whose editor sits in the Auto column, spanning
/// the rows). Wide: nothing changes. Narrow: the editor is moved over both columns, aligned to the right edge, raised and shadowed; its own
/// Width, rows and content stay. The page it belongs to is the nearest <see cref="UserControl"/> above it.
/// </summary>
public static class EditorDrawer
{
    /// <summary>Below this page width the editor overlays the list (a 1280 DIP window with the sidebar open leaves about 1040).</summary>
    public const double OverlayBelowWidth = 1200;

    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(EditorDrawer), new PropertyMetadata(false, OnEnabledChanged));

    private static readonly DependencyProperty StateProperty =
        DependencyProperty.RegisterAttached("State", typeof(DrawerState), typeof(EditorDrawer));

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    /// <summary>The rule on its own (pure, for tests): a known width below the threshold is an overlay.</summary>
    public static bool IsOverlay(double pageWidth) => pageWidth > 0 && pageWidth < OverlayBelowWidth;

    private sealed class DrawerState
    {
        public UserControl? Page;
        public bool Overlay;
        public int Column;
        public int ColumnSpan;
        public Thickness Margin;
        public HorizontalAlignment Horizontal;
        public int ZIndex;
        public Effect? Effect;
    }

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.Loaded -= OnLoaded;
        element.Unloaded -= OnUnloaded;
        if ((bool)e.NewValue)
        {
            element.Loaded += OnLoaded;
            element.Unloaded += OnUnloaded;
            if (element.IsLoaded)
            {
                OnLoaded(element, new RoutedEventArgs());
            }
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        var state = new DrawerState();
        element.SetValue(StateProperty, state);
        state.Page = FindPage(element);
        if (state.Page is { } page)
        {
            page.SizeChanged += (_, _) => Apply(element);
        }

        Apply(element);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // The page object is going away with the view; the handler is released with it. Put the element back so a cached view starts clean.
        if (sender is FrameworkElement element)
        {
            Restore(element);
        }
    }

    private static UserControl? FindPage(DependencyObject start)
    {
        for (var current = VisualTreeHelper.GetParent(start); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UserControl page)
            {
                return page;
            }
        }

        return null;
    }

    private static void Apply(FrameworkElement element)
    {
        if (element.GetValue(StateProperty) is not DrawerState state || state.Page is null)
        {
            return;
        }

        var overlay = IsOverlay(state.Page.ActualWidth);
        if (overlay == state.Overlay)
        {
            return;
        }

        if (overlay)
        {
            state.Column = Grid.GetColumn(element);
            state.ColumnSpan = Grid.GetColumnSpan(element);
            state.Margin = element.Margin;
            state.Horizontal = element.HorizontalAlignment;
            state.ZIndex = Panel.GetZIndex(element);
            state.Effect = (element as UIElement)?.Effect;
            Grid.SetColumn(element, 0);
            Grid.SetColumnSpan(element, 2);
            element.Margin = new Thickness(40, 0, 0, 0);
            element.HorizontalAlignment = HorizontalAlignment.Right;
            Panel.SetZIndex(element, 20);
            element.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Direction = 200, Opacity = 0.35 };
            state.Overlay = true;
        }
        else
        {
            Restore(element);
        }
    }

    private static void Restore(FrameworkElement element)
    {
        if (element.GetValue(StateProperty) is not DrawerState { Overlay: true } state)
        {
            return;
        }

        Grid.SetColumn(element, state.Column);
        Grid.SetColumnSpan(element, state.ColumnSpan);
        element.Margin = state.Margin;
        element.HorizontalAlignment = state.Horizontal;
        Panel.SetZIndex(element, state.ZIndex);
        element.Effect = state.Effect;
        state.Overlay = false;
    }
}
