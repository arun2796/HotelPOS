using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HotelPOS.Desktop.Controls;

namespace HotelPOS.Desktop.Modules.Billing;

public partial class CashierWorkspaceView : UserControl
{
    public CashierWorkspaceView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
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

    /// <summary>Below this page width (1366x768 at 125 % = 1093x614 DIP, 1024x768, 960x600) the workspace is master–detail: with a bill open the queue
    /// collapses (a "Bills (n)" drawer in the bill header brings it back) so the bill and the payment panel get the whole width, side by side.</summary>
    public const double StackedBelowWidth = 1104;

    /// <summary>Master–detail widths: the queue while no bill is open, and the payment column next to the bill (wider from <see cref="RoomyDetailWidth"/>).</summary>
    public const double StackedQueueWidth = 340;
    public const double StackedPayWidth = 300;
    public const double StackedPayWidthRoomy = 330;
    public const double RoomyDetailWidth = 1000;

    /// <summary>Below this page height (768-high windows with the licence banner, 1093x614, 960x600) the bill card is "short": the tax breakdown and the customer
    /// row scroll with the dish lines, and only the header, the Total row and Finalize / Reopen / Void stay pinned.</summary>
    public const double ShortBelowHeight = 600;

    /// <summary>The page itself only scrolls below this height; above it every card scrolls inside (lines, queue list, payment form).</summary>
    public const double MinPageHeight = 360;

    // Kept for the older checks (Phase 20 / FPG-UIWIN D4): both layouts now use MinPageHeight.
    public const double StackedMinHeight = MinPageHeight;
    public const double WideMinHeight = MinPageHeight;

    public static bool IsStacked(double width) => width > 0 && width < StackedBelowWidth;

    public static bool IsShort(double height) => height > 0 && height < ShortBelowHeight;

    /// <summary>The payment column width in master–detail for a page of the given width.</summary>
    public static double StackedPayWidthFor(double width) => width >= RoomyDetailWidth ? StackedPayWidthRoomy : StackedPayWidth;

    /// <summary>True while the master–detail layout is active; inherited by the templates (the bill header shows its "Bills (n)" drawer button).</summary>
    public static readonly DependencyProperty IsStackedLayoutProperty = DependencyProperty.RegisterAttached(
        "IsStackedLayout", typeof(bool), typeof(CashierWorkspaceView), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsStackedLayout(DependencyObject element) => (bool)element.GetValue(IsStackedLayoutProperty);

    public static void SetIsStackedLayout(DependencyObject element, bool value) => element.SetValue(IsStackedLayoutProperty, value);

    /// <summary>True on a short page (<see cref="ShortBelowHeight"/>); inherited by the bill and payment templates.</summary>
    public static readonly DependencyProperty IsShortLayoutProperty = DependencyProperty.RegisterAttached(
        "IsShortLayout", typeof(bool), typeof(CashierWorkspaceView), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsShortLayout(DependencyObject element) => (bool)element.GetValue(IsShortLayoutProperty);

    public static void SetIsShortLayout(DependencyObject element, bool value) => element.SetValue(IsShortLayoutProperty, value);

    /// <summary>Master–detail only: the queue is shown as a drawer over the open bill ("Bills (n)" in the bill header; closes on a pick, a click outside or Esc).</summary>
    public static readonly DependencyProperty IsQueueDrawerOpenProperty = DependencyProperty.Register(
        nameof(IsQueueDrawerOpen), typeof(bool), typeof(CashierWorkspaceView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((CashierWorkspaceView)d).Relayout()));

    public bool IsQueueDrawerOpen
    {
        get => (bool)GetValue(IsQueueDrawerOpenProperty);
        set => SetValue(IsQueueDrawerOpenProperty, value);
    }

    private MinSizeScrollViewer? _pageHost;
    private double _pageHostOriginalMinHeight;
    private INotifyPropertyChanged? _viewModel;

    // The shell page host never gives a page less than 520 DIP, so on a short window (1093x614, 960x600 with the licence banner) the WHOLE page would
    // scroll and carry the bill header and lines out of view. The cashier lowers that minimum while it is shown and scrolls inside its own cards instead.
    private void LowerPageHostMinHeight()
    {
        if (_pageHost is null)
        {
            for (DependencyObject? p = VisualTreeHelper.GetParent(this); p is not null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is MinSizeScrollViewer viewer && !ReferenceEquals(viewer, Host))
                {
                    _pageHost = viewer;
                    _pageHostOriginalMinHeight = viewer.MinContentHeight;
                    break;
                }
            }
        }

        if (_pageHost is not null)
        {
            _pageHost.MinContentHeight = Math.Min(_pageHostOriginalMinHeight, MinPageHeight);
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

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = e.NewValue as INotifyPropertyChanged;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        Relayout();
    }

    // Opening another bill (from the drawer or the queue) closes the drawer; opening / closing a bill switches master and detail.
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CashierWorkspaceViewModel.Detail) or nameof(CashierWorkspaceViewModel.HasSelection))
        {
            if (IsQueueDrawerOpen)
            {
                IsQueueDrawerOpen = false;
            }

            Relayout();
        }
    }

    private void OnScrimClicked(object sender, MouseButtonEventArgs e)
    {
        IsQueueDrawerOpen = false;
        e.Handled = true;
    }

    private bool HasSelection => (DataContext as CashierWorkspaceViewModel)?.HasSelection == true;

    // Phase 14 leftover: the layout is chosen from the width the view is offered, before its first measure, so a stacked width never gets one
    // pass of wide columns. SizeChanged still applies it for every later resize.
    private double _appliedWidth = -1;
    private double _appliedHeight = -1;
    private bool _appliedSelection;
    private bool _appliedDrawer;

    protected override Size MeasureOverride(Size constraint)
    {
        if (!double.IsInfinity(constraint.Width) && !double.IsInfinity(constraint.Height))
        {
            ApplyLayout(constraint.Width, constraint.Height);
        }

        return base.MeasureOverride(constraint);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width, e.NewSize.Height);

    private void Relayout()
    {
        if (_appliedWidth > 0)
        {
            ApplyLayout(_appliedWidth, _appliedHeight, force: true);
        }
    }

    private void ApplyLayout(double width, double height, bool force = false)
    {
        var selection = HasSelection;
        var drawer = IsQueueDrawerOpen;
        if (!force && width == _appliedWidth && height == _appliedHeight && selection == _appliedSelection && drawer == _appliedDrawer)
        {
            return;
        }

        _appliedWidth = width;
        _appliedHeight = height;
        _appliedSelection = selection;
        _appliedDrawer = drawer;

        LowerPageHostMinHeight();
        Host.MinContentHeight = MinPageHeight;
        SetIsShortLayout(this, IsShort(height));
        var stacked = IsStacked(width);
        SetIsStackedLayout(this, stacked);

        if (!stacked)
        {
            if (drawer)
            {
                IsQueueDrawerOpen = false;
            }

            ShowQueueInColumn();
            PayHost.Visibility = Visibility.Visible;
            var sizes = SizesFor(TierFor(width));
            QueueColumn.Width = new GridLength(sizes.Queue);
            BillColumn.MinWidth = sizes.BillMin;
            PayColumn.Width = new GridLength(sizes.Pay);
            GapOneColumn.Width = new GridLength(sizes.Gap);
            GapTwoColumn.Width = new GridLength(sizes.Gap);
            return;
        }

        if (!selection)
        {
            // Master: the queue and the "Select a bill" card; nothing to pay yet, so no payment column.
            if (drawer)
            {
                IsQueueDrawerOpen = false;
            }

            ShowQueueInColumn();
            QueueColumn.Width = new GridLength(StackedQueueWidth);
            GapOneColumn.Width = new GridLength(12);
            BillColumn.MinWidth = 280;
            GapTwoColumn.Width = new GridLength(0);
            PayColumn.Width = new GridLength(0);
            PayHost.Visibility = Visibility.Collapsed;
            return;
        }

        // Detail: bill and payment side by side over the full width; the queue only as a drawer.
        QueueColumn.Width = new GridLength(0);
        GapOneColumn.Width = new GridLength(0);
        BillColumn.MinWidth = 280;
        GapTwoColumn.Width = new GridLength(12);
        PayColumn.Width = new GridLength(StackedPayWidthFor(width));
        PayHost.Visibility = Visibility.Visible;
        if (drawer)
        {
            Grid.SetColumnSpan(QueueCard, 5);
            QueueCard.HorizontalAlignment = HorizontalAlignment.Left;
            QueueCard.Width = Math.Min(StackedQueueWidth, Math.Max(240, width - 64));
            Panel.SetZIndex(QueueCard, 10);
            QueueCard.SetResourceReference(EffectProperty, "Shadow.Popup");
            QueueCard.Visibility = Visibility.Visible;
            DrawerScrim.Visibility = Visibility.Visible;
        }
        else
        {
            QueueCard.Visibility = Visibility.Collapsed;
            DrawerScrim.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowQueueInColumn()
    {
        Grid.SetColumnSpan(QueueCard, 1);
        QueueCard.HorizontalAlignment = HorizontalAlignment.Stretch;
        QueueCard.Width = double.NaN;
        Panel.SetZIndex(QueueCard, 0);
        QueueCard.ClearValue(EffectProperty);
        QueueCard.Visibility = Visibility.Visible;
        DrawerScrim.Visibility = Visibility.Collapsed;
    }
}
