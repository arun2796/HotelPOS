using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using HotelPOS.Contracts.Enums;
using HotelPOS.Desktop.Controls;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Shell;

namespace HotelPOS.Desktop.Tests.Rendering;

// fa/desk: the confirmed defect was a 1366x768 window at 125 % (1093x614 DIP) where the stacked cashier scrolled the WHOLE page, so the selected bill's header
// and dish lines were out of view and only the taxes, the total and the payment form showed. The adaptive (master–detail) workspace must keep the bill header,
// at least one dish line, the Total row, a payment method and Complete payment inside the visible page area at once, for a bill with four lines.
public partial class ScreenRenderingTests
{
    [Theory]
    [InlineData(1093, 614, 120)]
    [InlineData(1024, 600, 96)]
    [InlineData(1180, 640, 96)]
    public void FaDesk_CashierBill_HeaderLinesTotalAndCompletePayment_AreAllInView(int w, int h, int dpi)
    {
        var report = new StringBuilder();
        var failures = new List<string>();
        RunOnUiThread(async () =>
        {
            EnsureApp();
            var env = new Environment();
            SetLongNames(env);
            env.Session.Start(LongLogin("Cashier"));
            var terminal = env.Settings.Current;
            terminal.DeviceType = DeviceType.Billing;
            env.Settings.Save(terminal);
            var cashier = env.Create<ShellViewModel>();
            await cashier.OnNavigatedToAsync(null);
            env.Realtime.Raise(ConnectionStatus.Connected);
            cashier.HandleShortcut(Key.B, ModifierKeys.Control);
            var workspace = (CashierWorkspaceViewModel)cashier.CurrentPage!;
            await workspace.SelectAsync(workspace.Bills.Single(b => b.Id == 1));
            workspace.Detail!.Lines.Count.Should().BeGreaterThanOrEqualTo(4, "the check needs a bill with four or more dish lines");
            foreach (var dark in new[] { false, true })
            {
                var theme = dark ? "dark" : "light";
                env.Theme.Apply(dark ? ThemeService.Dark : ThemeService.Light);
                await RenderLiveAsync(env, cashier, $"fa-cashier-{w}x{h}{(dpi == 96 ? string.Empty : "-dpi" + dpi)}-{theme}", w, h, dpi, FinalWinCapture, host =>
                {
                    void Check(string what, bool ok)
                    {
                        if (!ok)
                        {
                            failures.Add($"{w}x{h} {theme}: {what}");
                        }
                    }

                    var pageHost = Descendants<ScrollViewer>(host).First(v => System.Windows.Automation.AutomationProperties.GetAutomationId(v) == "PageHost");
                    var page = pageHost.TransformToAncestor(host).TransformBounds(new Rect(0, 0, pageHost.ViewportWidth, pageHost.ViewportHeight));
                    page.Intersect(new Rect(0, 0, w, h - 30)); // the harness window has no 30 DIP title bar
                    report.AppendLine($"{w}x{h} {theme}: page area y={page.Top:0}..{page.Bottom:0}, page scrolls by {pageHost.ScrollableHeight:0}");

                    bool InView(string label, FrameworkElement? element, Rect? within = null)
                    {
                        if (element is null || !element.IsVisible || element.ActualHeight <= 0)
                        {
                            Check($"{label} is not shown", false);
                            return false;
                        }

                        var r = element.TransformToAncestor(host).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                        var area = within is { } inner ? Rect.Intersect(page, inner) : page;
                        var ok = !area.IsEmpty && r.Top >= area.Top - 1 && r.Bottom <= area.Bottom + 1 && r.Left >= area.Left - 1 && r.Right <= area.Right + 1;
                        report.AppendLine($"  {label}: x={r.Left:0}..{r.Right:0} y={r.Top:0}..{r.Bottom:0} inView={ok}");
                        Check($"{label} inside the visible page area (y {r.Top:0}..{r.Bottom:0}, area {area.Top:0}..{area.Bottom:0})", ok);
                        return ok;
                    }

                    FrameworkElement? ById(string id) => Descendants<FrameworkElement>(host).FirstOrDefault(e => e.IsVisible && System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);

                    InView("Bill header", ById("BillHeader"));
                    InView("Total row", ById("BillTotalRow"));
                    var lines = ById("BillLines") as ScrollViewer;
                    if (lines is null)
                    {
                        Check("bill lines list not found", false);
                    }
                    else
                    {
                        var viewport = lines.TransformToAncestor(host).TransformBounds(new Rect(0, 0, lines.ViewportWidth, lines.ViewportHeight));
                        var first = Descendants<OrderLine>(lines).FirstOrDefault(l => l.IsVisible);
                        InView("First dish line", first, viewport);
                    }

                    var complete = Descendants<Button>(host).Where(b => b.IsVisible && b.ActualWidth > 0 && b.Style == (Style?)Application.Current.TryFindResource("Cashier.CompleteButton")).ToList();
                    Check($"exactly one Complete payment button (found {complete.Count})", complete.Count == 1);
                    if (complete.Count == 1)
                    {
                        InView("Complete payment", complete[0]);
                    }

                    var method = Descendants<ToggleButton>(host).FirstOrDefault(t => t.IsVisible && t.Style == (Style?)Application.Current.TryFindResource("PaymentPanel.Method"));
                    if (method is not null && Descendants<ScrollViewer>(host).FirstOrDefault(v => v.Name == "PaymentScroll" && v.IsVisible) is { } payScroll)
                    {
                        var viewport = payScroll.TransformToAncestor(host).TransformBounds(new Rect(0, 0, payScroll.ViewportWidth, payScroll.ViewportHeight));
                        InView("First payment method", method, viewport);
                    }
                    else
                    {
                        Check("payment method tiles not found", false);
                    }

                    // Master–detail (below 1104 DIP of page): with a bill open the queue is a drawer, opened from "Bills (n)" in the bill header.
                    var view = Descendants<CashierWorkspaceView>(host).Single();
                    var queue = (FrameworkElement)view.FindName("QueueCard");
                    if (CashierWorkspaceView.IsStacked(view.ActualWidth))
                    {
                        Check("the queue is collapsed while a bill is open (master–detail)", !queue.IsVisible);
                        InView("Bills drawer toggle", ById("QueueDrawerToggle"));
                        view.IsQueueDrawerOpen = true;
                        host.UpdateLayout();
                        InView("Queue drawer", queue);
                        view.IsQueueDrawerOpen = false;
                        host.UpdateLayout();
                        Check("the drawer closes again", !queue.IsVisible);
                    }
                    else
                    {
                        InView("Queue column", queue);
                    }

                    return Task.CompletedTask;
                });
            }

            env.Theme.Apply(ThemeService.Light);
            cashier.Dispose();
            terminal.DeviceType = DeviceType.Admin;
            env.Settings.Save(terminal);
        });
        _output.WriteLine(report.ToString());
        if (FinalWinCapture)
        {
            File.AppendAllText(Path.Combine(FinalDir, "fa-cashier-report.txt"), report.ToString());
        }

        if (failures.Count > 0) { _output.WriteLine("FAILURES: " + string.Join(" || ", failures)); }
        failures.Should().BeEmpty();
    }

    // Capture only (HOTELPOS_FINALWIN_CAPTURE=1): the wide sizes through the window-less harness, which is not clamped to the monitor size.
    [Fact]
    public void FaDesk_CaptureWideCashier()
    {
        if (!FinalWinCapture)
        {
            return;
        }

        RunOnUiThread(async () =>
        {
            EnsureApp();
            var env = new Environment();
            SetLongNames(env);
            env.Session.Start(LongLogin("Cashier"));
            var terminal = env.Settings.Current;
            terminal.DeviceType = DeviceType.Billing;
            env.Settings.Save(terminal);
            var cashier = env.Create<ShellViewModel>();
            await cashier.OnNavigatedToAsync(null);
            env.Realtime.Raise(ConnectionStatus.Connected);
            cashier.HandleShortcut(Key.B, ModifierKeys.Control);
            var workspace = (CashierWorkspaceViewModel)cashier.CurrentPage!;
            await workspace.SelectAsync(workspace.Bills.Single(b => b.Id == 1));
            foreach (var (w, h, dark) in new[] { (1920, 1080, false), (1920, 1080, true), (1366, 768, false) })
            {
                env.Theme.Apply(dark ? ThemeService.Dark : ThemeService.Light);
                cashier.ApplyWindowWidth(w);
                await RenderOnceAsync(env, cashier, $"fa-cashier-{w}x{h}-{(dark ? "dark" : "light")}", w, h);
            }

            env.Theme.Apply(ThemeService.Light);
            cashier.Dispose();
            terminal.DeviceType = DeviceType.Admin;
            env.Settings.Save(terminal);
        });
    }
}
