using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace HotelPOS.Desktop.Tests.Rendering;

/// <summary>Finds visible controls that layout pushed outside the window: a button the user cannot reach, text cut off at the
/// edge. Anything inside a ScrollViewer that really scrolls on that axis is reachable and therefore not reported.</summary>
internal static class LayoutAudit
{
    private const double Tolerance = 1.5;

    /// <summary>Visible leaf controls inspected by the last <see cref="Find"/>; a coverage guard against an audit that checks nothing.</summary>
    public static int LastCheckedCount { get; private set; }

    /// <summary>Texts that are shown shortened with an ellipsis (TextTrimming) because their box is narrower than the text. Informational: a long customer name may truncate legitimately, a button caption or price should not.</summary>
    public static List<string> LastTruncated { get; } = new();

    public static List<string> Find(FrameworkElement host, string screen)
    {
        var findings = new List<string>();
        LastCheckedCount = 0;
        LastTruncated.Clear();
        var width = host.ActualWidth;
        var height = host.ActualHeight;
        Walk(host, host, width, height, screen, findings);
        return findings;
    }

    private static void Walk(DependencyObject node, FrameworkElement host, double width, double height, string screen, List<string> findings)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is UIElement { Visibility: not Visibility.Visible })
            {
                continue;
            }

            if (child is FrameworkElement fe && IsLeaf(fe) && fe.ActualWidth > 0 && fe.ActualHeight > 0 && fe.Opacity > 0)
            {
                Check(fe, host, width, height, screen, findings);
            }

            Walk(child, host, width, height, screen, findings);
        }
    }

    private static bool IsLeaf(FrameworkElement fe) =>
        !fe.Name.StartsWith("PART_", StringComparison.Ordinal) && (fe is ButtonBase or TextBox or ComboBox or PasswordBox or ToggleButton
        || (fe is TextBlock { Text.Length: > 0 } && fe.TemplatedParent is null));

    private static void Check(FrameworkElement fe, FrameworkElement host, double width, double height, string screen, List<string> findings)
    {
        LastCheckedCount++;

        if (fe is TextBlock { TextTrimming: not TextTrimming.None, TextWrapping: TextWrapping.NoWrap, Text.Length: > 0 } block)
        {
            var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
            var natural = new FormattedText(block.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                typeface, block.FontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
            if (natural > block.ActualWidth + 1)
            {
                LastTruncated.Add($"{screen}: \"{Trim(block.Text)}\" needs {natural:0}px, has {block.ActualWidth:0}px");
            }
        }
        var scrollsX = false;
        var scrollsY = false;
        for (DependencyObject? p = VisualTreeHelper.GetParent(fe); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is ScrollViewer sv)
            {
                scrollsX |= sv.ScrollableWidth > 0 && sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled;
                scrollsY |= sv.ScrollableHeight > 0 && sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
            }
        }

        Rect bounds;
        try
        {
            bounds = fe.TransformToAncestor(host).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var outsideX = !scrollsX && (bounds.Right > width + Tolerance || bounds.Left < -Tolerance);
        var outsideY = !scrollsY && (bounds.Bottom > height + Tolerance || bounds.Top < -Tolerance);
        if (outsideX || outsideY)
        {
            var label = fe is TextBlock t ? $"\"{Trim(t.Text)}\"" : fe.GetType().Name + (string.IsNullOrEmpty(fe.Name) ? string.Empty : "#" + fe.Name);
            findings.Add($"{screen}: {label} at ({bounds.Left:0},{bounds.Top:0},{bounds.Right:0},{bounds.Bottom:0}) outside {width:0}x{height:0}");
        }
    }

    private static string Trim(string text) => text.Length <= 30 ? text : text[..30] + "…";
}
