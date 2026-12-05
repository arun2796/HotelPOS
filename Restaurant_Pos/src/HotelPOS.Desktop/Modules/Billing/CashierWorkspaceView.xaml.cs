using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HotelPOS.Desktop.Controls;

namespace HotelPOS.Desktop.Modules.Billing;

public partial class CashierWorkspaceView : UserControl
{
    public CashierWorkspaceView()
    {
        InitializeComponent();
    }

    /// <summary>Below this page width the queue narrows to 340 px so the three panes never need a horizontal scroll.</summary>
    public const double NarrowBelowWidth = 1200;

    /// <summary>Below this width (1024x768 terminals, 1366x768 at 125 %) the panes shrink again: queue 280, bill 300, payment 300.</summary>
    public const double MediumBelowWidth = 1080;

    /// <summary>Below this width the layout is compact (queue 240, bill 250, payment 262, 8 px gaps = 768 px) so a 1024 px screen still shows all three panes.</summary>
    public const double CompactBelowWidth = 920;

    public enum PaneTier
    {
        Wide,
        Narrow,
        Medium,
        Compact,
    }

    public readonly record struct PaneSizes(double Queue, double BillMin, double Pay, double Gap)
    {
        /// <summary>Smallest width at which all three panes fit without scrolling.</summary>
        public double RequiredWidth => Queue + BillMin + Pay + (2 * Gap);
    }

    public static PaneTier TierFor(double width) => width switch
    {
        <= 0 => PaneTier.Wide,
        < CompactBelowWidth => PaneTier.Compact,
        < MediumBelowWidth => PaneTier.Medium,
        < NarrowBelowWidth => PaneTier.Narrow,
        _ => PaneTier.Wide,
    };

    public static PaneSizes SizesFor(PaneTier tier) => tier switch
    {
        PaneTier.Compact => new PaneSizes(240, 250, 262, 8),
        PaneTier.Medium => new PaneSizes(280, 300, 300, 16),
        PaneTier.Narrow => new PaneSizes(340, 360, 340, 16),
        _ => new PaneSizes(400, 420, 340, 16),
    };

    // Keyboard focus inside the view makes the payment hotkeys and Esc work straight away.
    private void OnLoaded(object sender, RoutedEventArgs e) => Focus();

    /// <summary>Below this page width (a 1280 DIP window with the sidebar open) the layout is stacked: the queue on the left, the bill above the payment panel, which stays pinned at the bottom.</summary>
    public const double StackedBelowWidth = 1104;

    /// <summary>Phase 20: smallest page height of the stacked layout and of the three-pane layout; below it the workspace scrolls instead of squeezing the bill and the queue list.
    /// FPG-UIWIN D4: the stacked page no longer holds the payment panel (it is pinned in the Dock), so it needs far less than before.</summary>
    public const double StackedMinHeight = 560;
    public const double WideMinHeight = 640;

    public static bool IsStacked(double width) => width > 0 && width < StackedBelowWidth;

    /// <summary>True while the stacked layout is active; inherited by the templates so the bill card hides its own copy of the Finalize / Reopen / Void strip (the Dock shows it).</summary>
    public static readonly DependencyProperty IsStackedLayoutProperty = DependencyProperty.RegisterAttached(
        "IsStackedLayout", typeof(bool), typeof(CashierWorkspaceView), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsStackedLayout(DependencyObject element) => (bool)element.GetValue(IsStackedLayoutProperty);

    public static void SetIsStackedLayout(DependencyObject element, bool value) => element.SetValue(IsStackedLayoutProperty, value);

    /// <summary>Height of the pinned payment panel in the stacked layout: enough for its Complete payment footer plus part of the form, never more than about 45 % of the view.</summary>
    public static double PayPanelMaxHeight(double viewHeight) => Math.Max(190, viewHeight * 0.4);

    /// <summary>The shell page host never gives a page less than 520 DIP, so on a short window (960x600 with the licence banner) the whole page scrolls and the pinned Dock would sit below the fold.
    /// While the stacked layout is active the cashier lowers that minimum so the Dock is really pinned to the bottom of the visible area.</summary>
    public const double StackedPageHostMinHeight = 380;

    private bool _stacked;
    private MinSizeScrollViewer? _pageHost;
    private double _pageHostOriginalMinHeight;

    private void SetPageHostMinHeight(bool stacked)
    {
        if (_pageHost is null)
        {
            for (DependencyObject? p = VisualTreeHelper.GetParent(this); p is not null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is MinSizeScrollViewer viewer)
                {
                    _pageHost = viewer;
                    _pageHostOriginalMinHeight = viewer.MinContentHeight;
                    break;
                }
            }
        }

        if (_pageHost is not null)
        {
            _pageHost.MinContentHeight = stacked ? Math.Min(_pageHostOriginalMinHeight, StackedPageHostMinHeight) : _pageHostOriginalMinHeight;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_pageHost is not null)
        {
            _pageHost.MinContentHeight = _pageHostOriginalMinHeight;
            _pageHost = null;
        }

        _appliedWidth = -1;
        _appliedHeight = -1;
    }

    private void ApplyStacked(double height)
    {
        _stacked = true;
        SetIsStackedLayout(this, true);
        QueueColumn.Width = new GridLength(300);
        GapOneColumn.Width = new GridLength(12);
        BillColumn.MinWidth = 380;
        GapTwoColumn.Width = new GridLength(0);
        PayColumn.Width = new GridLength(0);
        BillHost.SetValue(Grid.ColumnSpanProperty, 3);
        StackedPayRow.Height = new GridLength(0);
        // The payment panel moves into the Dock (below the scrolling page), aligned with the bill column: its own footer (Complete payment) stays pinned.
        if (PayHost.Parent == Root)
        {
            Root.Children.Remove(PayHost);
            Dock.Children.Add(PayHost);
        }

        Grid.SetRow(PayHost, 1);
        Grid.SetColumn(PayHost, 0);
        Grid.SetColumnSpan(PayHost, 1);
        PayHost.Margin = new Thickness(0);
        PayHost.MaxHeight = PayPanelMaxHeight(height);
        PayScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Dock.Margin = new Thickness(16 + 300 + 12, 0, 16, 10);
        // The page runs the full height under the Dock: the queue column shows as many bills as fit, and the bill column keeps clear of the
        // Dock through its bottom margin (OnStackedGeometryChanged), which also lines the Dock up with the bill card's edges.
        Grid.SetRowSpan(Host, 2);
        Host.MinContentHeight = StackedMinHeight;
        SetPageHostMinHeight(true);
        AlignDock();
    }

    private void OnStackedGeometryChanged(object sender, SizeChangedEventArgs e) => AlignDock();

    // Stacked layout only: the Dock (Finalize / Reopen / Void and the payment panel) spans exactly the bill card's width, so Void never sticks out past
    // the card (a page scrollbar narrows the card), and the bill stops above the Dock instead of running under it.
    private void AlignDock()
    {
        if (!_stacked || !IsLoaded || BillHost.ActualWidth <= 0 || !IsAncestorOf(BillHost))
        {
            return;
        }

        var origin = BillHost.TransformToAncestor(this).Transform(new Point(0, 0));
        var left = Math.Max(0, Math.Round(origin.X));
        var right = Math.Max(0, Math.Round(ActualWidth - (origin.X + BillHost.ActualWidth)));
        if (Math.Abs(Dock.Margin.Left - left) > 0.5 || Math.Abs(Dock.Margin.Right - right) > 0.5)
        {
            Dock.Margin = new Thickness(left, 0, right, Dock.Margin.Bottom);
        }

        // Root's padding is 12 at the bottom; keep an 8 px gap above the Dock.
        var bottom = Dock.IsVisible ? Math.Max(0, Dock.ActualHeight + Dock.Margin.Bottom + 8 - 12) : 0;
        if (Math.Abs(BillHost.Margin.Bottom - bottom) > 0.5)
        {
            BillHost.Margin = new Thickness(0, 0, 0, bottom);
        }

        // The bill card keeps room for its header, a few lines, the totals and the customer row above the Dock; on a short window the page
        // scrolls (as before) instead of squeezing the lines to nothing. The queue column runs the full page height either way.
        var minHeight = Math.Max(StackedMinHeight, StackedBillMinHeight + 24 + bottom);
        if (Math.Abs(Host.MinContentHeight - minHeight) > 0.5)
        {
            Host.MinContentHeight = minHeight;
        }
    }

    /// <summary>Stacked layout: the least height the bill card gets above the pinned Dock (header, about two lines, totals, customer row).</summary>
    public const double StackedBillMinHeight = 440;

    // Phase 14 leftover: the layout is chosen from the width the view is offered, before its first measure, so a stacked width never gets one
    // pass of wide columns. SizeChanged still applies it for every later resize.
    private double _appliedWidth = -1;
    private double _appliedHeight = -1;

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsInfinity(constraint.Width) && !double.IsInfinity(constraint.Height))
        {
            ApplyLayout(constraint.Width, constraint.Height);
        }

        return base.MeasureOverride(constraint);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width, e.NewSize.Height);

    private void ApplyLayout(double width, double height)
    {
        if (width == _appliedWidth && height == _appliedHeight)
        {
            return;
        }

        _appliedWidth = width;
        _appliedHeight = height;
        if (IsStacked(width))
        {
            ApplyStacked(height);
            return;
        }

        if (_stacked)
        {
            _stacked = false;
            SetIsStackedLayout(this, false);
            BillHost.SetValue(Grid.ColumnSpanProperty, 1);
            if (PayHost.Parent == Dock)
            {
                Dock.Children.Remove(PayHost);
                Root.Children.Add(PayHost);
            }

            Grid.SetRow(PayHost, 0);
            Grid.SetColumn(PayHost, 4);
            Grid.SetColumnSpan(PayHost, 1);
            PayHost.Margin = new Thickness(0);
            PayHost.MaxHeight = double.PositiveInfinity;
            StackedPayRow.Height = new GridLength(0);
            PayScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            PayScroll.MaxHeight = double.PositiveInfinity;
            Dock.Margin = new Thickness(0);
            Grid.SetRowSpan(Host, 1);
            BillHost.Margin = new Thickness(0);
            SetPageHostMinHeight(false);
        }

        Host.MinContentHeight = WideMinHeight;

        var sizes = SizesFor(TierFor(width));
        QueueColumn.Width = new GridLength(sizes.Queue);
        BillColumn.MinWidth = sizes.BillMin;
        PayColumn.Width = new GridLength(sizes.Pay);
        GapOneColumn.Width = new GridLength(sizes.Gap);
        GapTwoColumn.Width = new GridLength(sizes.Gap);
    }
}
