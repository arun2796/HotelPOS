using System.Windows;
using System.Windows.Controls;
using FluentAssertions;
using Xunit;

namespace HotelPOS.Desktop.Tests.Rendering;

/// <summary>Proves the layout audit used by the resolution matrix really detects an unreachable control (negative control).</summary>
public class LayoutAuditTests
{
    [Fact]
    public void Find_ReportsAControlOutsideTheWindow_AndIgnoresOneInsideAScrollingViewer()
    {
        List<string>? findings = null;
        int checkedCount = 0;
        List<string>? scrolled = null;
        var thread = new Thread(() =>
        {
            var canvas = new Canvas { Width = 200, Height = 100 };
            var reachable = new Button { Content = "Pay", Width = 60, Height = 30 };
            var cutOff = new Button { Content = "Close day", Width = 80, Height = 30 };
            Canvas.SetLeft(reachable, 10);
            Canvas.SetLeft(cutOff, 190);
            canvas.Children.Add(reachable);
            canvas.Children.Add(cutOff);
            canvas.Measure(new Size(200, 100));
            canvas.Arrange(new Rect(0, 0, 200, 100));
            canvas.UpdateLayout();
            findings = LayoutAudit.Find(canvas, "synthetic");
            checkedCount = LayoutAudit.LastCheckedCount;

            var inner = new Canvas { Width = 600, Height = 30 };
            var far = new Button { Content = "Far", Width = 60, Height = 30 };
            Canvas.SetLeft(far, 500);
            inner.Children.Add(far);
            var viewer = new ScrollViewer { Width = 200, Height = 100, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = inner };
            viewer.Measure(new Size(200, 100));
            viewer.Arrange(new Rect(0, 0, 200, 100));
            viewer.UpdateLayout();
            scrolled = LayoutAudit.Find(viewer, "scrolling");
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        findings.Should().ContainSingle().Which.Should().Contain("synthetic").And.Contain("Button");
        checkedCount.Should().BeGreaterThanOrEqualTo(2, "both buttons were inspected");
        scrolled.Should().BeEmpty("a control inside a ScrollViewer that scrolls that way stays reachable");
    }
}
