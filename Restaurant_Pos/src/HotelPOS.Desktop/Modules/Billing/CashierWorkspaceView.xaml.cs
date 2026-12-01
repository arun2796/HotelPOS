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

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var sizes = SizesFor(TierFor(e.NewSize.Width));
        QueueColumn.Width = new GridLength(sizes.Queue);
        BillColumn.MinWidth = sizes.BillMin;
        PayColumn.Width = new GridLength(sizes.Pay);
        GapOneColumn.Width = new GridLength(sizes.Gap);
        GapTwoColumn.Width = new GridLength(sizes.Gap);
    }
}
