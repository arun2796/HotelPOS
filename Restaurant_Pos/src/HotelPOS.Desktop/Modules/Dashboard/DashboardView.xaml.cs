using System.Windows;
using System.Windows.Controls;

namespace HotelPOS.Desktop.Modules.Dashboard;

public partial class DashboardView : UserControl
{
    /// <summary>Content width under which the dashboard drops to two columns (Phase 21 A8: 1366×768 with the sidebar open).</summary>
    public const double CompactWidth = 1280;

    public DashboardView()
    {
        InitializeComponent();
    }

    // Five KPI cards (Phase 22 F4 added "Expenses today") shrink gracefully (the value is a DownOnly Viewbox) down to
    // about 225 px each, so one row needs ~1150 px; below that they go 3 + 2, and under 700 px they pair up.
    // Five figures in one row from 1000 px (a 1366 px window with the sidebar open): the strip reads as one line of
    // numbers instead of three tiles and two orphans. The tile's Viewbox shrinks the value when the column is narrow.
    // Phase px: one row of five from 900 px, which covers a 1366 px window at 125 % scaling with the rail collapsed (about 980 px
    // of content); a shorter last row is stretched by KpiStripPanel, so 3 + 2 never leaves an empty slot.
    public static int KpiColumnsFor(double width) => width < 600 ? 2 : width < 900 ? 3 : 5;

    public static int PanelColumnsFor(double width) => width < CompactWidth ? 2 : 3;

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        KpiRow.Columns = KpiColumnsFor(e.NewSize.Width);
        PanelRow.Columns = PanelColumnsFor(e.NewSize.Width);
    }
}
