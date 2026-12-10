using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HotelPOS.Desktop.Modules.Tables;

public partial class TableDetailsView : UserControl
{
    public TableDetailsView()
    {
        InitializeComponent();
    }

    // Client UAT 2026-12-10: Add guests opened below the fold of the scrolling pane and felt hidden. When it opens, scroll it into view.
    private void OnAddGuestsPanelVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is FrameworkElement panel)
        {
            panel.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(panel.BringIntoView));
        }
    }
}
