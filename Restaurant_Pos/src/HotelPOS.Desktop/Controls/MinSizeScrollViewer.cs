using System.Windows;
using System.Windows.Controls;

namespace HotelPOS.Desktop.Controls;

// UIX-001: the page host. A page is laid out to fill the viewport exactly as before; when the viewport is smaller than
// MinContentWidth x MinContentHeight (a 960x600 window at 200 % scale, a 1024x768 window at 125 %), the page keeps that minimum size
// and the viewer scrolls instead of clipping (nothing falls under the taskbar, the payment column stays reachable).
// A ScrollViewer measures its content with unlimited room, so a page whose root is a star-sized Grid would collapse; this control
// therefore sets the content's Width and Height itself: max(viewport, minimum).
public sealed class MinSizeScrollViewer : ScrollViewer
{
    public static readonly DependencyProperty MinContentWidthProperty =
        DependencyProperty.Register(nameof(MinContentWidth), typeof(double), typeof(MinSizeScrollViewer),
            new PropertyMetadata(880d, (d, _) => ((MinSizeScrollViewer)d).Fit()));

    public static readonly DependencyProperty MinContentHeightProperty =
        DependencyProperty.Register(nameof(MinContentHeight), typeof(double), typeof(MinSizeScrollViewer),
            new PropertyMetadata(520d, (d, _) => ((MinSizeScrollViewer)d).Fit()));

    public MinSizeScrollViewer()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        SizeChanged += (_, _) => Fit();
    }

    public double MinContentWidth
    {
        get => (double)GetValue(MinContentWidthProperty);
        set => SetValue(MinContentWidthProperty, value);
    }

    public double MinContentHeight
    {
        get => (double)GetValue(MinContentHeightProperty);
        set => SetValue(MinContentHeightProperty, value);
    }

    /// <summary>The content size for a viewer of this size: fills the viewer, never below the minimum (pure, for tests).</summary>
    public static Size ContentSizeFor(double width, double height, double minWidth, double minHeight, double barThickness)
    {
        var needsH = width < minWidth;
        var needsV = height - (needsH ? barThickness : 0) < minHeight;
        if (needsV)
        {
            needsH = width - barThickness < minWidth;
        }

        var availW = width - (needsV ? barThickness : 0);
        var availH = height - (needsH ? barThickness : 0);
        return new Size(Math.Max(availW, minWidth), Math.Max(availH, minHeight));
    }

    private void Fit()
    {
        if (Content is not FrameworkElement content || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        var size = ContentSizeFor(ActualWidth, ActualHeight, MinContentWidth, MinContentHeight, SystemParameters.VerticalScrollBarWidth);
        content.Width = size.Width;
        content.Height = size.Height;
    }
}
