using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Security;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Desktop.Controls;
using HotelPOS.Desktop.Modules.Admin;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Cash;
using HotelPOS.Desktop.Modules.MenuAdmin;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Shell;
using HotelPOS.Desktop.Tests.Support;
using HotelPOS.Testing;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Rendering;

// FPG-UIWIN final Windows UI/UX verification (section 9). Unlike the older harness, the content is hosted in a REAL (off-screen) Window, so
// Loaded and SizeChanged fire as in the shipped app: the shell reads the window width itself and the editor overlay drawer engages.
// FinalWin_CaptureScreens writes the PNGs (opt-in: HOTELPOS_FINALWIN_CAPTURE=1, folder from HOTELPOS_SCREENS_DIR); the other tests are
// ordinary automated checks (rail tooltips, drawer, focus walk, touch targets) and run with the suite.
public partial class ScreenRenderingTests
{
    private const string LongUser = "Venkataraghavan Subramanian Iyer (Waiter)";   // 41 characters
    private const string LongRestaurant = "Sri Venkateswara Pure Vegetarian Bhojanam";  // 41 characters

    private static bool FinalWinCapture => System.Environment.GetEnvironmentVariable("HOTELPOS_FINALWIN_CAPTURE") == "1";

    private static string FinalDir => Path.Combine(OutputDirectory);

    private static void SetLongNames(Environment env)
    {
        env.Get<ISystemApi>().GetPublicSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResult<List<SettingDto>>.Ok(new List<SettingDto> { new() { Key = SettingKeys.RestaurantName, Value = LongRestaurant } }));
    }

    private static LoginResponse LongLogin(string roles)
    {
        var login = TestData.Login("longname", roles: roles);
        return login with { User = login.User with { DisplayName = LongUser } };
    }

    /// <summary>Renders the screen inside an off-screen Window of the given DIP size (Loaded/SizeChanged fire), runs <paramref name="inspect"/> on the laid-out host, then optionally saves a PNG at the given DPI.</summary>
    private static async Task<string> RenderLiveAsync(Environment env, object screen, string name, int width, int height, double dpi = 96, bool save = true, Func<FrameworkElement, Task>? inspect = null)
    {
        env.Main.CurrentScreen = screen;
        var main = new MainWindow { DataContext = env.Main };
        var root = (FrameworkElement)main.Content;
        main.Content = null;
        var host = new Border { Child = root, Background = (Brush)Application.Current.Resources["Brush.Background"], Width = width, Height = height };
        TextElement.SetFontFamily(host, (FontFamily)Application.Current.Resources["Font.Body"]);
        host.SetResourceReference(TextElement.FontSizeProperty, "Font.Size.Body");
        TextElement.SetForeground(host, (Brush)Application.Current.Resources["Brush.TextPrimary"]);
        host.DataContext = env.Main;

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = host,
        };
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        host.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        host.UpdateLayout();
        // The OS may clamp a window larger than the monitor; the shell then must still be told the target width.
        if (screen is ShellViewModel shell)
        {
            shell.ApplyWindowWidth(width);
            host.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            host.UpdateLayout();
        }

        if (s_layoutFindings is not null)
        {
            s_layoutFindings.AddRange(LayoutAudit.Find(host, name));
            s_layoutChecked += LayoutAudit.LastCheckedCount;
            s_truncated.AddRange(LayoutAudit.LastTruncated);
        }

        if (inspect is not null)
        {
            await inspect(host);
        }

        var path = Path.Combine(FinalDir, name + ".png");
        if (save)
        {
            SavePng(host, width, height, dpi, path);
        }

        window.Content = null;
        host.Child = null;
        window.Close();
        return path;
    }

    private static void SavePng(FrameworkElement visual, double width, double height, double dpi, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Round(width * dpi / 96.0), (int)Math.Round(height * dpi / 96.0), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static string Describe(DependencyObject? d) => d switch
    {
        null => "(none)",
        ButtonBase b => $"{d.GetType().Name} \"{ContentText(b)}\"" + AutoName(b),
        FrameworkElement fe => $"{d.GetType().Name}{(string.IsNullOrEmpty(fe.Name) ? string.Empty : "#" + fe.Name)}" + AutoName(fe) + (fe is TextBox tb ? $" text=\"{tb.Text}\"" : string.Empty),
        _ => d.GetType().Name,
    };

    private static string AutoName(DependencyObject d)
    {
        var name = System.Windows.Automation.AutomationProperties.GetName(d);
        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(d);
        return (string.IsNullOrEmpty(name) ? string.Empty : $" [name={name}]") + (string.IsNullOrEmpty(id) ? string.Empty : $" [id={id}]");
    }

    private static string ContentText(ContentControl c) => c.Content switch
    {
        string s => s,
        null => string.Empty,
        var o => o.GetType().Name,
    };


    // ------------------------------------------------------------------ screenshots
    [Fact]
    public void FinalWin_CaptureScreens()
    {
        if (!FinalWinCapture)
        {
            return;
        }

        var findings = new List<string>();
        var diagnostics = new RenderDiagnostics();
        RunOnUiThread(async () =>
        {
            EnsureApp();
            Directory.CreateDirectory(FinalDir);
            s_layoutFindings = findings;
            s_layoutChecked = 0;
            s_truncated.Clear();
            var env = new Environment();
            SetLongNames(env);

            async Task Shot(object screen, string name, int w, int h, double dpi = 96, bool dark = false, Func<FrameworkElement, Task>? inspect = null)
            {
                if (dark)
                {
                    env.Theme.Apply(ThemeService.Dark);
                }

                await RenderLiveAsync(env, screen, $"{name}-{w}x{h}{(dpi == 96 ? string.Empty : "-dpi" + dpi)}-{(dark ? "dark" : "light")}", w, h, dpi, true, inspect);
                if (dark)
                {
                    env.Theme.Apply(ThemeService.Light);
                }
            }

            // ---- admin shell, 40-character user and restaurant names
            env.Session.Start(LongLogin("Admin"));
            var admin = env.Create<ShellViewModel>();
            await admin.OnNavigatedToAsync(null);
            env.Realtime.Raise(ConnectionStatus.Connected);
            await Shot(admin, "shell-admin", 1920, 1080);
            await Shot(admin, "shell-admin", 1366, 768);
            await Shot(admin, "shell-admin", 1366, 768, 96, true);
            await Shot(admin, "shell-admin", 1920, 1080, 144);   // 1920x1080 @150 % = 1280x720 DIP
            await Shot(admin, "shell-admin", 1097, 617, 168, true); // 1920x1080 @175 %
            await Shot(admin, "shell-admin", 1024, 768);
            await Shot(admin, "shell-admin", 1024, 768, 96, true);
            await Shot(admin, "shell-admin", 960, 600, 192);          // MinSize / 1920x1080 @200 %
            await Shot(admin, "shell-admin", 960, 600, 192, true);

            // ---- top bar overflow menu (the popup is a separate window, so the menu itself is rendered)
            foreach (var dark in new[] { false, true })
            {
                if (dark) { env.Theme.Apply(ThemeService.Dark); }
                await RenderLiveAsync(env, admin, "shell-overflow-menu-probe", 1366, 768, 96, false, host =>
                {
                    var overflow = Descendants<Button>(host).First(b => b.Name == "OverflowButton");
                    var menu = overflow.ContextMenu!;
                    menu.DataContext = admin;
                                        var clone = new ContextMenu();
                    foreach (var item in menu.Items.OfType<MenuItem>())
                    {
                        clone.Items.Add(new MenuItem { Header = item.Header is string ? item.Header : (item.Header as FrameworkElement)?.ToString() ?? "version", IsEnabled = item.IsEnabled });
                    }

                    clone.Items.Insert(4, new Separator());
                    clone.Measure(new Size(420, 400));
                    clone.Arrange(new Rect(0, 0, clone.DesiredSize.Width, clone.DesiredSize.Height));
                    clone.UpdateLayout();
                    SavePng(clone, clone.DesiredSize.Width, clone.DesiredSize.Height, 96, Path.Combine(FinalDir, $"shell-overflow-menu-{(dark ? "dark" : "light")}.png"));
                    return Task.CompletedTask;
                });
                if (dark) { env.Theme.Apply(ThemeService.Light); }
            }

            // ---- Users with the editor open: the overlay drawer below 1200 DIP
            await admin.NavigateToAsync(ModuleRegistry.Users, null);
            var users = (UsersViewModel)admin.CurrentPage!;
            users.SelectedUser = users.Users[1];
            users.EditCommand.Execute(null);
            await Shot(admin, "users-editor-drawer", 1366, 768);
            await Shot(admin, "users-editor-drawer", 1024, 768);
            await Shot(admin, "users-editor-drawer", 1024, 768, 96, true);
            await Shot(admin, "users-editor-drawer", 960, 600, 192);

            await admin.NavigateToAsync(ModuleRegistry.Menu, null);
            var menuVm = (MenuAdminViewModel)admin.CurrentPage!;
            menuVm.Items.SelectedItem = menuVm.Items.Items[0];
            await menuVm.Items.EditCommand.ExecuteAsync(null);
            await Shot(admin, "menu-items-editor-drawer", 960, 600, 192, true);

            await admin.NavigateToAsync(ModuleRegistry.Devices, null);
            var devices = (DevicesViewModel)admin.CurrentPage!;
            devices.SelectedDevice = devices.Devices.First();
            await Shot(admin, "devices-credentials", 1366, 768);
            await Shot(admin, "devices-credentials", 1024, 768, 96, true);

            // ---- Kitchen board with an order-level cooking note
            var kitchenApi = env.Get<HotelPOS.Desktop.Services.Api.IKitchenApi>();
            var open = (await kitchenApi.GetOpenAsync(null, default)).Data!;
            var noted = open.Tickets.Select((t, i) => i switch
            {
                0 => t with { OrderNotes = "Birthday table - bring the biryani and the payasam together, no peanuts at all (allergy)." },
                3 => t with { OrderNotes = "Less spicy for the child." },
                _ => t,
            }).ToList();
            kitchenApi.GetOpenAsync(Arg.Any<int?>(), Arg.Any<CancellationToken>())
                .Returns(ApiResult<HotelPOS.Contracts.Kitchen.KitchenTicketListDto>.Ok(new HotelPOS.Contracts.Kitchen.KitchenTicketListDto { Tickets = noted, ServerTimeUtc = open.ServerTimeUtc }));
            await admin.NavigateToAsync(ModuleRegistry.KitchenDisplay, null);
            await Shot(admin, "kitchen-order-notes", 1366, 768);
            await Shot(admin, "kitchen-order-notes", 1024, 768, 96, true);
            await Shot(admin, "kitchen-order-notes", 960, 600, 192);

            // ---- Day End: exceptions card (no-shift payments)
            var cashApi = env.Get<HotelPOS.Desktop.Services.Api.ICashApi>();
            var pre = (await cashApi.GetPrecheckAsync(null, default)).Data!;
            var withExceptions = pre with
            {
                Summary = pre.Summary with
                {
                    Exceptions = new[]
                    {
                        new DayEndExceptionRowDto { PaymentId = 1, BillId = 88, BillLabel = "INV-2026-000412 · T07", Method = "Cash", Amount = 1250m, CashierName = "Priya (Cashier)", ApprovedByName = "Meena (Manager)", AtUtc = DateTime.UtcNow.AddHours(-2) },
                        new DayEndExceptionRowDto { PaymentId = 2, BillId = 91, BillLabel = "INV-2026-000419 · Takeaway", Method = "UPI", Amount = 480m, CashierName = "Karthik Subramaniam (Cashier)", ApprovedByName = null, AtUtc = DateTime.UtcNow.AddHours(-1) },
                    },
                },
            };
            cashApi.GetPrecheckAsync(Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>()).Returns(ApiResult<DayEndPrecheckDto>.Ok(withExceptions));
            await admin.NavigateToAsync(ModuleRegistry.DayEnd, null);
            var dayEnd = (DayEndViewModel)admin.CurrentPage!;
            dayEnd.Step = DayEndStep.Summary;
            await Shot(admin, "dayend-exceptions", 1366, 768);
            await Shot(admin, "dayend-exceptions", 1024, 768, 96, true);
            await Shot(admin, "dayend-exceptions", 960, 600, 192);
            admin.Dispose();

            // ---- waiter home: table cards including paid orders (touch density)
            env.Get<IFloorApi>().GetMyTablesAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<WaiterTablesOverviewDto>.Ok(new WaiterTablesOverviewDto
            {
                Tables = new[]
                {
                    new MyTableDto { TableId = 1, TableCode = "T01", SectionName = "Ground Floor", TableStatus = TableStatus.Occupied, GuestCount = 3, ActiveOrderCount = 1, PrimaryOrderId = 101, PrimaryOrderNumber = 1001, PrimaryOrderStatus = OrderStatus.Ready, ReadyItemCount = 2, ReadyTicketCount = 1, LastActivityUtc = DateTime.UtcNow.AddMinutes(-4), OrderAmount = 840m },
                    new MyTableDto { TableId = 2, TableCode = "T02", SectionName = "Ground Floor", TableStatus = TableStatus.Occupied, GuestCount = 2, ActiveOrderCount = 1, PrimaryOrderId = 102, PrimaryOrderNumber = 1002, PrimaryOrderStatus = OrderStatus.Paid, LastActivityUtc = DateTime.UtcNow.AddMinutes(-9), OrderAmount = 1260m },
                    new MyTableDto { TableId = 3, TableCode = "T03", SectionName = "First Floor", TableStatus = TableStatus.Occupied, GuestCount = 6, ActiveOrderCount = 2, PrimaryOrderId = 103, PrimaryOrderNumber = 1003, PrimaryOrderStatus = OrderStatus.Paid, ReadyItemCount = 1, LastActivityUtc = DateTime.UtcNow.AddMinutes(-2), OrderAmount = 3480m, HasOtherWaiterOrders = true, OtherWaiterOrderCount = 1 },
                    new MyTableDto { TableId = 4, TableCode = "T04", SectionName = "Banquet Hall (private dining)", MergedTableCodes = new[] { "T05", "T06" }, TableStatus = TableStatus.Occupied, GuestCount = 12, ActiveOrderCount = 1, PrimaryOrderId = 104, PrimaryOrderNumber = 1004, PrimaryOrderStatus = OrderStatus.Completed, LastActivityUtc = DateTime.UtcNow.AddMinutes(-30), OrderAmount = 12480m },
                },
                TableCount = 4, TotalGuestCount = 23, ActiveOrderCount = 5, ReadyItemCount = 3, TotalOrderAmount = 18060m, ServerTimeUtc = DateTime.UtcNow,
            }));
            env.Theme.ApplyDensity(ThemeService.Comfort);
            env.Session.Start(LongLogin("Waiter"));
            var waiter = env.Create<ShellViewModel>();
            await waiter.OnNavigatedToAsync(null);
            env.Realtime.Raise(ConnectionStatus.Connected);
            await waiter.NavigateToAsync(ModuleRegistry.Dashboard, null);
            await Shot(waiter, "waiter-dashboard-paid-tables", 1366, 768);
            await Shot(waiter, "waiter-dashboard-paid-tables", 1024, 768, 96, true);
            await Shot(waiter, "waiter-dashboard-paid-tables", 960, 600, 192);
            await waiter.NavigateToAsync(ModuleRegistry.Tables, null);
            var tablesVm = (HotelPOS.Desktop.Modules.Tables.TableMapViewModel)waiter.CurrentPage!;
            tablesVm.ViewMode = HotelPOS.Desktop.Modules.Tables.TableMapViewModel.MyTablesMode;
            await tablesVm.RefreshMyTablesAsync();
            await Shot(waiter, "waiter-my-tables-paid", 1024, 768);
            await Shot(waiter, "waiter-my-tables-paid", 1366, 768, 96, true);
            waiter.Dispose();
            env.Theme.ApplyDensity(ThemeService.Compact);

            // ---- cashier workspace: primary actions and the cash-received (over-tender) prompt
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
            var bill = workspace.Detail!;
            // Over-tender: the guest hands over 2,000 for a bill of about 1,000 -> "Change due" must be shown, Confirm stays reachable.
            bill.Payment!.TenderedText = "2000";
            var reach = new StringBuilder();
            async Task Cash(string name, int w, int h, double dpi = 96, bool dark = false) =>
                await Shot(cashier, name, w, h, dpi, dark, host => { reach.AppendLine(PrimaryActionReport($"{name}-{w}x{h}{(dark ? "-dark" : string.Empty)}", host, h)); return Task.CompletedTask; });
            await Cash("cashier-overtender", 1920, 1080);
            await Cash("cashier-overtender", 1366, 768);
            await Cash("cashier-overtender", 1366, 768, 96, true);
            await Cash("cashier-overtender", 1093, 614, 120);
            await Cash("cashier-overtender", 1024, 768);
            await Cash("cashier-overtender", 1024, 768, 96, true);
            await Cash("cashier-overtender", 960, 600, 192);
            File.WriteAllText(Path.Combine(FinalDir, "primary-actions-report.txt"), reach.ToString());
            cashier.Dispose();
            terminal.DeviceType = DeviceType.Admin;
            env.Settings.Save(terminal);

            s_layoutFindings = null;
            File.WriteAllLines(Path.Combine(FinalDir, "finalwin-layout-findings.txt"), findings);
            File.WriteAllLines(Path.Combine(FinalDir, "finalwin-truncated.txt"), s_truncated.Distinct());
        }, diagnostics);
    }

    /// <summary>For each primary action of the cashier bill (Finalize / Void / Confirm payment), where it sits in the window and whether the user needs to scroll to reach it.</summary>
    private static string PrimaryActionReport(string screen, FrameworkElement host, double windowHeight)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"== {screen} (window {host.ActualWidth:0}x{host.ActualHeight:0})");
        foreach (var b in Descendants<Button>(host))
        {
            var text = ContentText(b);
            var auto = System.Windows.Automation.AutomationProperties.GetName(b);
            var isPrimary = text.StartsWith("Finalize", StringComparison.OrdinalIgnoreCase) || text == "Void" || text.StartsWith("Pay", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("Reopen", StringComparison.OrdinalIgnoreCase) || b.Command is not null && b.Style == (Style?)Application.Current.TryFindResource("Cashier.CompleteButton");
            if (!isPrimary || !b.IsVisible || b.ActualWidth == 0)
            {
                continue;
            }

            var r = b.TransformToAncestor(host).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight));
            var inView = r.Top >= 0 && r.Bottom <= windowHeight + 1;
            var scrolls = false;
            for (DependencyObject? p = VisualTreeHelper.GetParent(b); p is not null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is ScrollViewer { ScrollableHeight: > 0 })
                {
                    scrolls = true;
                }
            }

            sb.AppendLine($"  {(string.IsNullOrEmpty(text) ? auto : text),-28} y={r.Top:0}..{r.Bottom:0} size={b.ActualWidth:0}x{b.ActualHeight:0} enabled={b.IsEnabled} visibleWithoutScroll={inView} insideScrollableArea={scrolls}");
        }

        return sb.ToString();
    }

    // ------------------------------------------------------------------ PageHeader with long titles
    [Fact]
    public void FinalWin_CapturePageHeaderLongTitles()
    {
        if (!FinalWinCapture)
        {
            return;
        }

        RunOnUiThread(async () =>
        {
            EnsureApp();
            var env = new Environment();
            foreach (var (w, dark) in new[] { (960, false), (1366, true) })
            {
                if (dark) { env.Theme.Apply(ThemeService.Dark); }
                var header = new PageHeader
                {
                    Title = "Quarterly consolidated tax filing and period close checklist for all branches",
                    Description = "A deliberately long description that explains in detail what this page does, who may use it, which approvals are required and what happens afterwards, so that wrapping behaviour can be judged.",
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new Button { Content = "Export to spreadsheet", Margin = new Thickness(0, 0, 8, 0) },
                            new Button { Content = "Print", Margin = new Thickness(0, 0, 8, 0) },
                            new Button { Content = "Add new item", Style = (Style)Application.Current.Resources["Button.Primary"] },
                        },
                    },
                };
                var page = new Border { Padding = new Thickness(24), Background = (Brush)Application.Current.Resources["Brush.Background"], Child = header, Width = w, Height = 220 };
                TextElement.SetFontFamily(page, (FontFamily)Application.Current.Resources["Font.Body"]);
                TextElement.SetForeground(page, (Brush)Application.Current.Resources["Brush.TextPrimary"]);
                page.Measure(new Size(w, 400));
                page.Arrange(new Rect(0, 0, w, 220));
                page.UpdateLayout();
                _output.WriteLine($"PageHeader {w}: header height {header.ActualHeight:0}");
                SavePng(page, w, 220, 96, Path.Combine(FinalDir, $"pageheader-long-title-{w}-{(dark ? "dark" : "light")}.png"));
                if (dark) { env.Theme.Apply(ThemeService.Light); }
            }

            await Task.CompletedTask;
        });
    }

    // ------------------------------------------------------------------ automated checks (run with the suite)
    [Fact]
    public void FinalWin_RailHasTooltips_DrawerOverlays_FocusWalkReachesActions_TouchTargetsReported()
    {
        if (!FinalWinCapture)
        {
            return; // opt-in: a real window plus Activate() hung the shared WPF UI thread for the following render tests in a full-suite run
        }

        var report = new StringBuilder();
        try
        {
        RunOnUiThread(async () =>
        {
            EnsureApp();
            var env = new Environment();
            SetLongNames(env);

            // -------- compact rail: every nav item and footer icon has a tooltip; names stay available as tooltips only
            env.Session.Start(LongLogin("Admin"));
            var admin = env.Create<ShellViewModel>();
            await admin.OnNavigatedToAsync(null);
            await RenderLiveAsync(env, admin, "rail-probe", 1024, 768, 96, false, host =>
            {
                admin.IsSidebarCollapsed.Should().BeTrue("1024 DIP is below the 1280 DIP rail threshold and the real window reports its width");
                var sidebar = (Border)((FrameworkElement)host).FindName("Sidebar")! ?? Descendants<Border>(host).First(b => b.Name == "Sidebar");
                sidebar.ActualWidth.Should().BeApproximately(68, 0.6);
                var items = Descendants<ListBoxItem>(sidebar).Where(i => i.IsVisible).ToList();
                items.Should().NotBeEmpty();
                var missing = items.Where(i => i.ToolTip is null).Select(i => (i.DataContext as NavItemViewModel)?.Title ?? "?").ToList();
                report.AppendLine($"Rail: {items.Count} visible nav items, without tooltip: [{string.Join(", ", missing)}]");
                missing.Should().BeEmpty("a text-less rail icon must say what it is");
                foreach (var b in Descendants<Button>(sidebar).Where(b => b.IsVisible))
                {
                    b.ToolTip.Should().NotBeNull($"sidebar button {Describe(b)} needs a tooltip");
                }

                // nav icon column: each icon is centred in the 68 DIP rail
                foreach (var item in items.Take(12))
                {
                    var glyph = Descendants<TextBlock>(item).First(t => t.Name == "Glyph");
                    var gc = glyph.TransformToAncestor(sidebar).TransformBounds(new Rect(0, 0, glyph.ActualWidth, glyph.ActualHeight));
                    ((gc.Left + gc.Right) / 2).Should().BeApproximately(34, 4, $"(6 DIP list scrollbar shifts the icons 3 DIP left when the nav list scrolls) nav icon of {(item.DataContext as NavItemViewModel)?.Title} is centred in the rail");
                }

                return Task.CompletedTask;
            });

            // -------- editor overlay drawer: below 1200 DIP the editor covers both columns, at 1366 it is a side column
            await admin.NavigateToAsync(ModuleRegistry.Users, null);
            var users = (UsersViewModel)admin.CurrentPage!;
            users.SelectedUser = users.Users[1];
            users.EditCommand.Execute(null);
            await RenderLiveAsync(env, admin, "drawer-probe-1024", 1024, 768, 96, false, host =>
            {
                var editor = Descendants<Border>(host).First(b => EditorDrawer.GetEnabled(b));
                var span = Grid.GetColumnSpan(editor);
                var bounds = editor.TransformToAncestor(host).TransformBounds(new Rect(0, 0, editor.ActualWidth, editor.ActualHeight));
                report.AppendLine($"Drawer @1024: columnSpan={span} editor x={bounds.Left:0}..{bounds.Right:0} y={bounds.Top:0}..{bounds.Bottom:0}");
                span.Should().Be(2, "below 1200 DIP the editor is an overlay drawer");
                bounds.Right.Should().BeLessOrEqualTo(host.ActualWidth + 1);
                bounds.Bottom.Should().BeLessOrEqualTo(host.ActualHeight + 1);
                return Task.CompletedTask;
            });
            await RenderLiveAsync(env, admin, "drawer-probe-1920", 1920, 1080, 96, false, host =>
            {
                var editor = Descendants<Border>(host).First(b => EditorDrawer.GetEnabled(b));
                report.AppendLine($"Drawer @1920: columnSpan={Grid.GetColumnSpan(editor)}");
                Grid.GetColumnSpan(editor).Should().Be(1, "at 1920 the editor is a side column");
                return Task.CompletedTask;
            });
            admin.Dispose();

            // -------- cashier: keyboard focus walk and touch targets
            env.Session.Start(LongLogin("Cashier"));
            var terminal = env.Settings.Current;
            terminal.DeviceType = DeviceType.Billing;
            env.Settings.Save(terminal);
            var cashier = env.Create<ShellViewModel>();
            await cashier.OnNavigatedToAsync(null);
            cashier.HandleShortcut(Key.B, ModifierKeys.Control);
            var workspace = (CashierWorkspaceViewModel)cashier.CurrentPage!;
            await workspace.SelectAsync(workspace.Bills.Single(b => b.Id == 1));
            foreach (var (w, h) in new[] { (1366, 768), (1024, 768) })
            {
                await RenderLiveAsync(env, cashier, $"focuswalk-{w}", w, h, 96, false, async host =>
                {
                    var window = Window.GetWindow(host)!;
                    window.Activate();
                    await Dispatcher.Yield(DispatcherPriority.Input);
                    var steps = new List<string>();
                    var withoutVisual = new List<string>();
                    var reached = new HashSet<string>();
                    host.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                    for (var i = 0; i < 140; i++)
                    {
                        var focused = Keyboard.FocusedElement as DependencyObject ?? FocusManager.GetFocusedElement(window) as DependencyObject;
                        if (focused is null)
                        {
                            break;
                        }

                        var description = Describe(focused);
                        if (steps.Count > 0 && steps[0] == description && steps.Count > 3)
                        {
                            break;
                        }

                        steps.Add(description);
                        if (focused is Button { IsVisible: true } btn)
                        {
                            var text = ContentText(btn);
                            foreach (var key in new[] { "Finalize", "Void", "Reopen", "Split bill", "Customer", "Next bill" })
                            {
                                if (text.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                                {
                                    reached.Add(key);
                                }
                            }

                            if (btn.Style == (Style?)Application.Current.TryFindResource("Cashier.CompleteButton"))
                            {
                                reached.Add("ConfirmPayment");
                            }

                            if (btn.FocusVisualStyle is null && !IsSelfDrawingFocus(btn))
                            {
                                withoutVisual.Add(description);
                            }
                        }

                        ((focused as FrameworkElement) ?? host).MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                        await Dispatcher.Yield(DispatcherPriority.Input);
                    }

                    report.AppendLine($"Focus walk cashier @{w}: {steps.Count} tab stops; primary actions reached: [{string.Join(", ", reached.OrderBy(x => x))}]");
                    report.AppendLine("  Buttons with no FocusVisualStyle and no self-drawn focus: [" + string.Join("; ", withoutVisual.Distinct()) + "]");
                    foreach (var s in steps)
                    {
                        report.AppendLine("    " + s);
                    }

                    steps.Count.Should().BeGreaterThan(10, "the keyboard must be able to walk through the cashier screen (focus/activation available)");
                    reached.Should().Contain(new[] { "Finalize", "ConfirmPayment" }, "Tab must reach the primary bill actions (Void is hidden for a bill that is not yet invoiced)");

                    // touch targets: every visible, enabled button that is not part of another control's template
                    var small = new List<string>();
                    foreach (var b in Descendants<ButtonBase>(host).Where(b => b.IsVisible && b.ActualWidth > 0 && b.TemplatedParent is null && b is not ToggleButton { Name: "PART_Toggle" }))
                    {
                        if (b.ActualWidth < 40 || b.ActualHeight < 40)
                        {
                            small.Add($"{Describe(b)} {b.ActualWidth:0}x{b.ActualHeight:0} (primary-style={IsPrimaryStyle(b)})");
                        }
                    }

                    report.AppendLine($"Touch targets < 40 DIP on cashier @{w} (compact density): {small.Count}");
                    foreach (var s in small.Distinct())
                    {
                        report.AppendLine("    " + s);
                    }
                });
            }

            cashier.Dispose();
            terminal.DeviceType = DeviceType.Admin;
            env.Settings.Save(terminal);

            // -------- waiter on the touch (comfort) density
            env.Theme.ApplyDensity(ThemeService.Comfort);
            env.Session.Start(LongLogin("Waiter"));
            var waiter = env.Create<ShellViewModel>();
            await waiter.OnNavigatedToAsync(null);
            await RenderLiveAsync(env, waiter, "waiter-touch-probe", 1024, 768, 96, false, host =>
            {
                var small = new List<string>();
                var total = 0;
                foreach (var b in Descendants<ButtonBase>(host).Where(b => b.IsVisible && b.ActualWidth > 0 && b.TemplatedParent is null))
                {
                    total++;
                    if (b.ActualWidth < 40 || b.ActualHeight < 40)
                    {
                        small.Add($"{Describe(b)} {b.ActualWidth:0}x{b.ActualHeight:0} (primary-style={IsPrimaryStyle(b)})");
                    }
                }

                report.AppendLine($"Touch targets < 40 DIP on waiter home @1024 (comfort density): {small.Count} of {total} buttons");
                foreach (var s in small.Distinct())
                {
                    report.AppendLine("    " + s);
                }

                return Task.CompletedTask;
            });
            waiter.Dispose();
            env.Theme.ApplyDensity(ThemeService.Compact);
        });
        }
        finally
        {
            var dir = FinalWinCapture ? FinalDir : Path.GetTempPath();
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "finalwin-checks-report.txt"), report.ToString());
            _output.WriteLine(report.ToString());
        }
    }

    // ------------------------------------------------------------------ D4: the cashier primary actions stay reachable at the minimum sizes
    // Finalize / Complete payment / Void must be visible inside the window (not below the fold of a scrolling page) and not covered by another element,
    // in light and dark, at the minimum window (960x600 = 1920x1080 at 200 %), 1024x768, 1366x768 at 125 % and the roomy sizes. The harness window is 30 DIP
    // taller than a real viewport (no title bar), so the bounds are checked against height - 30. PNGs are written only with HOTELPOS_FINALWIN_CAPTURE=1.
    [Theory]
    [InlineData(960, 600, 192)]
    [InlineData(1024, 768, 96)]
    [InlineData(1093, 614, 120)]
    [InlineData(1366, 768, 96)]
    [InlineData(1920, 1080, 96)]
    public void FinalWin_CashierPrimaryActions_AreInsideTheWindow_AndNotCovered(int w, int h, int dpi)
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
            workspace.Detail!.Payment!.TenderedText = "2000";
            foreach (var dark in new[] { false, true })
            {
                var theme = dark ? "dark" : "light";
                env.Theme.Apply(dark ? ThemeService.Dark : ThemeService.Light);
                await RenderLiveAsync(env, cashier, $"cashier-d4-{w}x{h}{(dpi == 96 ? string.Empty : "-dpi" + dpi)}-{theme}", w, h, dpi, FinalWinCapture, host =>
                {
                    void Check(string what, bool ok)
                    {
                        if (!ok)
                        {
                            failures.Add($"{w}x{h} {theme}: {what}");
                        }
                    }

                    var buttons = Descendants<Button>(host).Where(b => b.IsVisible && b.ActualWidth > 0).ToList();
                    var finalize = buttons.Where(b => ContentText(b).StartsWith("Finalize", StringComparison.OrdinalIgnoreCase)).ToList();
                    var voids = buttons.Where(b => ContentText(b) == "Void").ToList();
                    var complete = buttons.Where(b => b.Style == (Style?)Application.Current.TryFindResource("Cashier.CompleteButton")).ToList();
                    Check($"expected exactly one visible Finalize/Void/Complete button, found {finalize.Count}/{voids.Count}/{complete.Count}", finalize.Count == 1 && voids.Count == 1 && complete.Count == 1);
                    if (finalize.Count != 1 || voids.Count != 1 || complete.Count != 1)
                    {
                        return Task.CompletedTask;
                    }

                    var viewportBottom = h - 30;
                    var pageHost = Descendants<ScrollViewer>(host).First(v => System.Windows.Automation.AutomationProperties.GetAutomationId(v) == "PageHost");
                    foreach (var (label, button) in new[] { ("Finalize", finalize[0]), ("Void", voids[0]), ("Complete payment", complete[0]) })
                    {
                        var r = button.TransformToAncestor(host).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                        report.AppendLine($"{w}x{h} {theme} {label}: x={r.Left:0}..{r.Right:0} y={r.Top:0}..{r.Bottom:0} size={r.Width:0}x{r.Height:0}");
                        Check($"{label} inside the window (y {r.Top:0}..{r.Bottom:0}, real viewport bottom {viewportBottom})", r.Top >= 0 && r.Bottom <= viewportBottom + 1 && r.Left >= 0 && r.Right <= w + 1);
                        Check($"{label} keeps its touch height ({r.Height:0})", r.Height >= 40);
                        // Not hidden by the shell (top bar, banner strip, status bar) and not scrolled away: inside the visible page area, which is the PageHost viewport.
                        var pageRect = pageHost.TransformToAncestor(host).TransformBounds(new Rect(0, 0, pageHost.ViewportWidth, pageHost.ViewportHeight));
                        Check($"{label} inside the visible page area (y {r.Top:0}..{r.Bottom:0}, page area {pageRect.Top:0}..{pageRect.Bottom:0})", r.Top >= pageRect.Top - 1 && r.Bottom <= pageRect.Bottom + 1 && r.Left >= pageRect.Left - 1 && r.Right <= pageRect.Right + 1);
                        report.AppendLine($"  {label}: page area y={pageRect.Top:0}..{pageRect.Bottom:0}, page scrolls by {pageHost.ScrollableHeight:0} DIP");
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
            File.AppendAllText(Path.Combine(FinalDir, "cashier-d4-report.txt"), report.ToString());
        }

        if (failures.Count > 0) { _output.WriteLine("FAILURES: " + string.Join(" || ", failures)); }
        failures.Should().BeEmpty();
    }

    private static bool IsPrimaryStyle(Control c)
    {
        for (var style = c.Style; style is not null; style = style.BasedOn)
        {
            foreach (var key in new[] { "Button.Primary", "Button.PrimaryOutline", "Button.Large", "Button.Danger", "Cashier.CompleteButton" })
            {
                if (Application.Current.TryFindResource(key) is Style s && ReferenceEquals(s, style))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Controls whose own template draws the keyboard focus (so a null FocusVisualStyle is fine).
    private static bool IsSelfDrawingFocus(Button b) => b.Template?.Triggers.OfType<Trigger>().Any(t => t.Property == UIElement.IsKeyboardFocusedProperty || t.Property == UIElement.IsKeyboardFocusWithinProperty) == true;
}
