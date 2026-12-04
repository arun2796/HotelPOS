using System.Windows;
using System.Windows.Controls;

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

    /// <summary>Phase 20: smallest page height of the stacked layout and of the three-pane layout; below it the workspace scrolls instead of squeezing the bill and the queue list.</summary>
    public const double StackedMinHeight = 960;
    public const double WideMinHeight = 640;

    public static bool IsStacked(double width) => width > 0 && width < StackedBelowWidth;

    private bool _stacked;

    private void ApplyStacked(double height)
    {
        _stacked = true;
        QueueColumn.Width = new GridLength(300);
        GapOneColumn.Width = new GridLength(12);
        BillColumn.MinWidth = 380;
        GapTwoColumn.Width = new GridLength(0);
        PayColumn.Width = new GridLength(0);
        BillHost.SetValue(Grid.ColumnSpanProperty, 3);
        Grid.SetRow(PayHost, 1);
        Grid.SetColumn(PayHost, 2);
        Grid.SetColumnSpan(PayHost, 3);
        PayHost.Margin = new Thickness(0, 12, 0, 0);
        StackedPayRow.Height = GridLength.Auto;
        PayScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        // Phase 20: stacked panes need room for the bill lines, totals and actions above the pinned payment panel; shorter windows scroll.
        Host.MinContentHeight = StackedMinHeight;
        PayScroll.MaxHeight = Math.Max(260, Math.Max(height, StackedMinHeight) * 0.4);
    }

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
            BillHost.SetValue(Grid.ColumnSpanProperty, 1);
            Grid.SetRow(PayHost, 0);
            Grid.SetColumn(PayHost, 4);
            Grid.SetColumnSpan(PayHost, 1);
            PayHost.Margin = new Thickness(0);
            StackedPayRow.Height = new GridLength(0);
            PayScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            PayScroll.MaxHeight = double.PositiveInfinity;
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
