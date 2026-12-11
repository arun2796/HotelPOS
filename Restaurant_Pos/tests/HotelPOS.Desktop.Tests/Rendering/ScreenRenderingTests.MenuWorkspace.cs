using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Shell;
using HotelPOS.Testing;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Rendering;

// Client UAT 2026-12-11 (desktop): with several guests or joined tables the seating chips and the serving chips wrapped into many rows
// above the menu and left the dishes almost no room. The real order builder is rendered with 2, 4, 8, 10 and 16 guests on one table
// and on joined tables T01 + T02, at 1024x768, 1366x768, 1920x1080 and at raised Windows scaling (1366x768 at 125% = 1093x614 DIPs,
// 1920x1080 at 150% = 1280x720 DIPs). The menu must stay the main workspace, the summary line must name the party, and resizing or a
// theme switch must keep the cart, the quantities and the chairs chosen. Pictures: "menu-workspace-*.png" under the screens folder.
public partial class ScreenRenderingTests
{
    [Theory]
    [InlineData(1024, 768)]
    [InlineData(1366, 768)]
    [InlineData(1920, 1080)]
    [InlineData(1093, 614)]
    [InlineData(1280, 720)]
    public void OrderBuilder_ManyGuestsOrJoinedTables_KeepTheMenuTheMainWorkspace(int width, int height)
    {
        var bindingErrors = new BindingErrorListener();
        var problems = new List<string>();
        var measured = new List<string>();
        try
        {
            RunOnUiThread(async () =>
            {
                EnsureApp();
                Directory.CreateDirectory(OutputDirectory);
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
                var env = new Environment();
                env.Session.Start(TestData.Login("waiter1", roles: "Waiter"));
                var shell = env.Create<ShellViewModel>();
                await shell.OnNavigatedToAsync(null);

                foreach (var (guests, joined) in new[] { (2, false), (4, false), (8, false), (8, true), (10, true), (16, true) })
                {
                    var name = $"{width}x{height}-{guests}g-{(joined ? "joined" : "single")}";
                    var floor = WorkspaceFloor(joined);
                    var builder = env.Create<OrderBuilderViewModel>(floor, Substitute.For<IOrdersApi>());
                    await shell.ShowPageAsync(builder, new OrderBuilderContext(1, "T01", OrderBuilderMode.NewOrder, guests));

                    var tables = joined ? "Tables T01 + T02" : "Table T01";
                    if (!builder.SeatingSummaryText.StartsWith($"{tables} | {guests} guests | Chairs ", StringComparison.Ordinal))
                    {
                        problems.Add($"{name}: summary reads '{builder.SeatingSummaryText}'");
                    }

                    if (builder.IsChairPanelOpen)
                    {
                        problems.Add($"{name}: the chair panel should start folded once the party's chairs are picked");
                    }

                    // Folded: the menu has most of the height.
                    await MeasureWorkspaceAsync(env, shell, builder, width, height, $"menu-workspace-{name}-folded", (menu, send, panel) =>
                    {
                        measured.Add($"{name} folded: menu {menu:0}px of {height} (view {s_lastViewSize.Width:0}x{s_lastViewSize.Height:0})");
                        if (menu < height * 0.5)
                        {
                            problems.Add($"{name}: folded, the menu has only {menu:0}px of {height}px");
                        }

                        if (send > height + 0.5)
                        {
                            problems.Add($"{name}: Send to kitchen ends at {send:0}px, below the {height}px window");
                        }
                    });

                    // Change chairs opened through the button's automation Toggle (16 chairs and 16 seats at most): still at least one full
                    // row of dishes, the panel capped.
                    await MeasureWorkspaceAsync(env, shell, builder, width, height, guests >= 8 ? $"menu-workspace-{name}-open" : null, (menu, send, panel) =>
                    {
                        measured.Add($"{name} open: menu {menu:0}px, panel {panel:0}px");
                        if (!builder.IsChairPanelOpen || panel <= 0)
                        {
                            problems.Add($"{name}: Change chairs did not open the panel through its Toggle pattern");
                        }

                        if (menu < 180)
                        {
                            problems.Add($"{name}: with the chair panel open the menu has only {menu:0}px");
                        }

                        if (panel > 221)
                        {
                            problems.Add($"{name}: the chair panel is {panel:0}px tall; it must be capped");
                        }

                        if (send > height + 0.5)
                        {
                            problems.Add($"{name}: Send to kitchen ends at {send:0}px with the panel open");
                        }
                    }, toggleWithAutomation: true);
                    builder.ToggleChairPanelCommand.Execute(null);
                    builder.OnNavigatedFrom();
                }

                // State survives resizing, folding and a theme switch: 8 guests on T01 + T02, dishes for two seats, quantities set.
                {
                    var builder = env.Create<OrderBuilderViewModel>(WorkspaceFloor(joined: true), Substitute.For<IOrdersApi>());
                    await shell.ShowPageAsync(builder, new OrderBuilderContext(1, "T01", OrderBuilderMode.NewOrder, 8));
                    builder.ToggleChairPanelCommand.Execute(null);
                    builder.SeatPicks[0].IsOn = true;
                    builder.SeatPicks[5].IsOn = true;
                    builder.AddItemCommand.Execute(builder.Items.First(i => !i.IsSoldOut && !i.HasModifiers && !i.HasPortions));
                    builder.IncreaseCommand.Execute(builder.Cart.Single());
                    var seat = builder.SelectedSeat;
                    var chairs = builder.ChairPicks.Where(c => c.IsSelected).Select(c => c.Id).ToList();
                    var serving = builder.ServingSummaryText;
                    if (serving != "Serve to: T01 Seat 1, T01 Seat 6")
                    {
                        problems.Add($"serving summary reads '{serving}'");
                    }

                    foreach (var (w, h, dark) in new[] { (1920, 1080, false), (1024, 768, true), (1366, 768, false) })
                    {
                        env.Theme.Apply(dark ? ThemeService.Dark : ThemeService.Light);
                        await MeasureWorkspaceAsync(env, shell, builder, w, h, w == width && h == height ? null : $"menu-workspace-resize-{w}x{h}{(dark ? "-dark" : string.Empty)}", (_, _, _) => { });
                        builder.ToggleChairPanelCommand.Execute(null);
                        if (builder.Cart.Count != 1 || builder.Cart[0].Quantity != 2 || builder.SelectedSeat != seat
                            || !builder.ChairPicks.Where(c => c.IsSelected).Select(c => c.Id).SequenceEqual(chairs) || builder.ServingSummaryText != serving)
                        {
                            problems.Add($"{w}x{h}{(dark ? " dark" : string.Empty)}: the cart, quantity or chairs changed after a resize or fold");
                        }
                    }

                    env.Theme.Apply(ThemeService.Light);
                    builder.OnNavigatedFrom();
                }

                // A held (draft) order on joined tables, opened to edit (live walk 2026-12-11: its bill was missing from the summary).
                {
                    var orders = Substitute.For<IOrdersApi>();
                    orders.GetAsync(78, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
                    {
                        Id = 78, OrderNumber = 1078, TableId = 1, TableCode = "T01", BillLetter = "A", Status = OrderStatus.Draft, GuestCount = 8, CanModify = true, RowVersion = "RV",
                        Chairs = new[] { 101, 102, 103, 104, 201, 202, 203, 204 }
                            .Select(id => new OrderChairDto { ChairId = id, ChairNumber = id % 100, TableId = id / 100, TableCode = $"T0{id / 100}", IsActive = true }).ToList(),
                    }));
                    var builder = env.Create<OrderBuilderViewModel>(WorkspaceFloor(joined: true), orders);
                    await shell.ShowPageAsync(builder, new OrderBuilderContext(1, "T01", OrderBuilderMode.EditDraft, 8, 78, 1078));
                    if (!builder.SeatingSummaryText.StartsWith("Tables T01 + T02 | Bill A | 8 guests | ", StringComparison.Ordinal))
                    {
                        problems.Add($"held order: summary reads '{builder.SeatingSummaryText}'");
                    }

                    builder.OnNavigatedFrom();
                }

                // Adding to a sent order on joined tables: Bill A is in the summary; the seating chips are not offered.
                {
                    var orders = Substitute.For<IOrdersApi>();
                    orders.GetAsync(77, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(new OrderDetailDto
                    {
                        Id = 77, OrderNumber = 1077, TableId = 1, TableCode = "T01", BillLetter = "A", Status = OrderStatus.Submitted, GuestCount = 8, CanModify = true, RowVersion = "RV",
                    }));
                    var builder = env.Create<OrderBuilderViewModel>(WorkspaceFloor(joined: true), orders);
                    await shell.ShowPageAsync(builder, new OrderBuilderContext(1, "T01", OrderBuilderMode.AppendItems, 8, 77, 1077));
                    if (builder.SeatingSummaryText != "Tables T01 + T02 | Bill A | 8 guests")
                    {
                        problems.Add($"append: summary reads '{builder.SeatingSummaryText}'");
                    }

                    foreach (var dark in new[] { false, true })
                    {
                        env.Theme.Apply(dark ? ThemeService.Dark : ThemeService.Light);
                        await MeasureWorkspaceAsync(env, shell, builder, width, height, $"menu-workspace-{width}x{height}-append-8g-joined{(dark ? "-dark" : string.Empty)}", (menu, _, _) =>
                        {
                            if (menu < height * 0.5)
                            {
                                problems.Add($"append ({(dark ? "dark" : "light")}): the menu has only {menu:0}px of {height}px");
                            }
                        });
                    }

                    env.Theme.Apply(ThemeService.Light);
                    builder.OnNavigatedFrom();
                }

                shell.Dispose();
            });
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
        }

        _output.WriteLine(string.Join(System.Environment.NewLine, measured));
        bindingErrors.Errors.Should().BeEmpty("the order builder must bind cleanly");
        problems.Should().BeEmpty();
    }

    // T01 (8 chairs) on its own, or T01 + T02 (8 chairs each) joined; every chair free, seats T01A..T01H (and T02A..T02H).
    private static IFloorApi WorkspaceFloor(bool joined)
    {
        ChairDto Chair(int tableId, string code, int number) => new() { Id = tableId * 100 + number, TableId = tableId, TableCode = code, Number = number, Status = ChairStatus.Free };
        TableDto Table(int id, string code) => new()
        {
            Id = id, Code = code, SectionId = 1, Capacity = 8, Status = TableStatus.Available, IsActive = true, RowVersion = "v1",
            Chairs = Enumerable.Range(1, 8).Select(n => Chair(id, code, n)).ToList(),
            SeatCodes = Enumerable.Range(0, 8).Select(i => $"{code}{(char)('A' + i)}").ToList(),
        };
        var t01 = Table(1, "T01");
        var tables = new List<TableDto>();
        if (joined)
        {
            tables.Add(t01 with { MergedTableCodes = new[] { "T02" }, MergedTableIds = new[] { 2 }, TableGroupId = 9 });
            tables.Add(Table(2, "T02") with { MergedIntoTableId = 1, MergedIntoTableCode = "T01", TableGroupId = 9 });
        }
        else
        {
            tables.Add(t01);
        }

        var floor = Substitute.For<IFloorApi>();
        floor.GetMapAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(ApiResult<TableMapDto>.Ok(new TableMapDto
        {
            Sections = new[] { new TableMapSectionDto { Id = 1, Name = "Ground Floor", Tables = tables } },
        }));
        return floor;
    }

    [ThreadStatic]
    private static Size s_lastViewSize;

    // Renders the shell at the given size and hands over the menu's height, the bottom of Send to kitchen and the chair panel's height.
    private static async Task MeasureWorkspaceAsync(Environment env, object screen, OrderBuilderViewModel builder, int width, int height, string? picture,
        Action<double, double, double> check, bool toggleWithAutomation = false)
    {
        env.Main.CurrentScreen = screen;
        var window = new MainWindow { DataContext = env.Main };
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        var host = new Border { Child = root, Background = (Brush)Application.Current.Resources["Brush.Background"] };
        TextElement.SetFontFamily(host, (FontFamily)Application.Current.Resources["Font.Body"]);
        host.SetResourceReference(TextElement.FontSizeProperty, "Font.Size.Body");
        TextElement.SetForeground(host, (Brush)Application.Current.Resources["Brush.TextPrimary"]);
        host.DataContext = env.Main;
        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        host.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        host.UpdateLayout();

        var view = AllDescendants(host).OfType<OrderBuilderView>().Single();
        if (toggleWithAutomation)
        {
            // Live walk 2026-12-11: Change chairs must work through its own Toggle pattern too (keyboard, screen readers, UI Automation),
            // not only through a mouse click that runs a command.
            var toggle = AllDescendants(view).OfType<System.Windows.Controls.Primitives.ToggleButton>()
                .Single(b => AutomationProperties.GetAutomationId(b) == "OrderBuilder.ChangeChairs");
            ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle)).Toggle();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            host.UpdateLayout();
        }

        var menu = AllDescendants(view).OfType<ItemsControl>().Single(i => ReferenceEquals(i.ItemsSource, builder.Items));
        var send = AllDescendants(view).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "SendToKitchen");
        var panel = AllDescendants(view).OfType<FrameworkElement>().Single(e => AutomationProperties.GetAutomationId(e) == "OrderBuilder.ChairPanel");
        var sendBottom = send.TranslatePoint(new Point(0, send.ActualHeight), host).Y;
        s_lastViewSize = new Size(view.ActualWidth, view.ActualHeight);
        check(menu.ActualHeight, sendBottom, panel.Visibility == Visibility.Visible ? panel.ActualHeight : 0);

        if (picture is not null)
        {
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            await using var file = File.Create(Path.Combine(OutputDirectory, picture + ".png"));
            encoder.Save(file);
        }

        host.Child = null;
        window.Close();
    }
}
