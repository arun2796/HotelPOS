using System.Windows;
using System.Windows.Shapes;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Desktop.Modules.Common;

namespace HotelPOS.Desktop.Controls;

/// <summary>
/// Paints a chart shape or legend dot in the colour of a status, from the same map the status chips use
/// (<see cref="StatusLabels.AccentBrushKey(StatusDisplay)"/>): <c>&lt;Ellipse controls:StatusPaint.Display="{Binding Display}" /&gt;</c>.
/// The fill is a resource reference, so it follows a live light/dark switch.
/// </summary>
public static class StatusPaint
{
    public static readonly DependencyProperty DisplayProperty =
        DependencyProperty.RegisterAttached("Display", typeof(StatusDisplay), typeof(StatusPaint),
            new PropertyMetadata(default(StatusDisplay), OnDisplayChanged));

    public static StatusDisplay GetDisplay(DependencyObject element) => (StatusDisplay)element.GetValue(DisplayProperty);

    public static void SetDisplay(DependencyObject element, StatusDisplay value) => element.SetValue(DisplayProperty, value);

    public static readonly DependencyProperty ToneProperty =
        DependencyProperty.RegisterAttached("Tone", typeof(StatusTone), typeof(StatusPaint),
            new PropertyMetadata((StatusTone)(-1), (d, e) =>
            {
                if (d is Shape shape)
                {
                    shape.SetResourceReference(Shape.FillProperty, StatusLabels.SolidBrushKey((StatusTone)e.NewValue));
                }
            }));

    public static StatusTone GetTone(DependencyObject element) => (StatusTone)element.GetValue(ToneProperty);

    public static void SetTone(DependencyObject element, StatusTone value) => element.SetValue(ToneProperty, value);

    private static void OnDisplayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Shape shape && e.NewValue is StatusDisplay display)
        {
            shape.SetResourceReference(Shape.FillProperty, StatusLabels.AccentBrushKey(display));
        }
    }
}
