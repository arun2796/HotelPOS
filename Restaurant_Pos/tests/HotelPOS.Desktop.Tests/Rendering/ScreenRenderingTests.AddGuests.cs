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
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Rendering;

// Client UAT 2026-12-10: the Add guests panel on joined tables T01 + T02 (Bill A, 4 guests on T01, T02 free with one chair being cleaned, two chairs ticked),
// rendered in the 360 px table-details pane of a 1366x768 laptop, light and dark ("addguests-light.png", "addguests-dark.png" under the screens folder).
public partial class ScreenRenderingTests
{
    [Fact]
    public void AddGuestsPanel_RendersInLightAndDark_WithConfirmVisibleAndNoHorizontalScroll()
    {
        var bindingErrors = new BindingErrorListener();
        var problems = new List<string>();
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

                ChairDto Chair(int tableId, string code, int number, ChairStatus status = ChairStatus.Free, string? letter = null, int? orderId = null) =>
                    new() { Id = tableId * 100 + number, TableId = tableId, TableCode = code, Number = number, Status = status, BillLetter = letter, ActiveOrderId = orderId };
                var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
                var t01 = new TableDto
                {
                    Id = 1, Code = "T01", SectionId = 1, Capacity = 4, Status = TableStatus.Preparing, IsActive = true, CurrentOrderId = 1, GuestCount = 4, RowVersion = "v1",
                    MergedTableCodes = new[] { "T02" }, MergedTableIds = new[] { 2 }, TableGroupId = 9,
                    Chairs = Enumerable.Range(1, 4).Select(n => Chair(1, "T01", n, ChairStatus.Occupied, "A", 1)).ToList(),
                };
                var t02 = new TableDto
                {
                    Id = 2, Code = "T02", SectionId = 1, Capacity = 6, Status = TableStatus.Occupied, IsActive = true, MergedIntoTableId = 1, MergedIntoTableCode = "T01", TableGroupId = 9, RowVersion = "v1",
                    Chairs = Enumerable.Range(1, 6).Select(n => n == 6 ? Chair(2, "T02", n, ChairStatus.Cleaning) : n == 5 ? Chair(2, "T02", n, ChairStatus.Reserved) : Chair(2, "T02", n)).ToList(),
                };
                var order = new OrderDetailDto
                {
                    Id = 1, OrderNumber = 1012, TableId = 1, TableCode = "T01", BillLetter = "A", WaiterId = 7, Status = OrderStatus.Preparing, CanModify = true, RowVersion = "RV1", GuestCount = 4,
                    Chairs = new[] { 101, 102, 103, 104 }.Select(id => new OrderChairDto { ChairId = id, ChairNumber = id % 100, TableId = 1, TableCode = "T01", IsActive = true }).ToList(),
                };
                var orders = Substitute.For<IOrdersApi>();
                orders.GetAsync(1, Arg.Any<CancellationToken>()).Returns(ApiResult<OrderDetailDto>.Ok(order));
                var tile1 = new TableTileViewModel(t01, now);
                var tiles = new List<TableTileViewModel> { tile1, new(t02, now) };
                var vm = new TableDetailsViewModel(Substitute.For<IFloorApi>(), orders, Substitute.For<ILocalDraftStore>(), Substitute.For<INavigationService>(),
                    Substitute.For<IDialogService>(), Substitute.For<INotificationService>(), _ => { }, () => Task.CompletedTask, canTakeOrders: true, currentUserId: 7,
                    mergeCandidates: () => tiles);
                vm.Show(tile1);
                await vm.ReloadOrderAsync();
                vm.OpenAddGuestsCommand.Execute(null);
                vm.AddGuestTables[1].Chairs[0].IsSelected = true;
                vm.AddGuestTables[1].Chairs[1].IsSelected = true;

                foreach (var dark in new[] { false, true })
                {
                    env.Theme.Apply(dark ? ThemeService.Dark : ThemeService.Light);
                    var view = new TableDetailsView { DataContext = vm };
                    var host = new Border { Child = view, Padding = new Thickness(20), Background = (Brush)Application.Current.Resources["Brush.Background"] };
                    TextElement.SetFontFamily(host, (FontFamily)Application.Current.Resources["Font.Body"]);
                    host.SetResourceReference(TextElement.FontSizeProperty, "Font.Size.Body");
                    TextElement.SetForeground(host, (Brush)Application.Current.Resources["Brush.TextPrimary"]);
                    const int width = 400, height = 690;
                    host.Measure(new Size(width, height));
                    host.Arrange(new Rect(0, 0, width, height));
                    await Dispatcher.Yield(DispatcherPriority.Loaded);
                    host.UpdateLayout();
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    host.UpdateLayout();

                    var scroll = AllDescendants(view).OfType<ScrollViewer>().First();
                    if (scroll.ScrollableWidth > 0.5)
                    {
                        problems.Add($"{(dark ? "dark" : "light")}: the pane scrolls horizontally by {scroll.ScrollableWidth:0}px");
                    }

                    var confirm = AllDescendants(view).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "ConfirmAddGuests");
                    var bottom = confirm.TranslatePoint(new Point(0, confirm.ActualHeight), host).Y;
                    if (confirm.ActualHeight <= 0 || bottom > height)
                    {
                        problems.Add($"{(dark ? "dark" : "light")}: Confirm guests is not inside the {height}px pane (bottom {bottom:0})");
                    }

                    if (!string.Equals(confirm.Content as string, "Confirm 2 guests", StringComparison.Ordinal))
                    {
                        problems.Add($"Confirm shows '{confirm.Content}'");
                    }

                    var theme = dark ? "dark" : "light";
                    var panel = AllDescendants(view).OfType<FrameworkElement>().Single(e => AutomationProperties.GetAutomationId(e) == "AddGuestsPanel");
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + panel.TranslatePoint(new Point(0, 0), scroll).Y - 4);
                    host.UpdateLayout();
                    SavePng(host, width, height, $"addguests-{theme}.png");
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + panel.TranslatePoint(new Point(0, panel.ActualHeight), scroll).Y - scroll.ViewportHeight + 4);
                    host.UpdateLayout();
                    SavePng(host, width, height, $"addguests-{theme}-chairs.png");

                    host.Child = null;
                }

                env.Theme.Apply(ThemeService.Light);
            });
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
        }

        bindingErrors.Errors.Should().BeEmpty("the Add guests panel must bind cleanly");
        problems.Should().BeEmpty();
    }

    private static void SavePng(FrameworkElement host, int width, int height, string name)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(OutputDirectory, name));
        encoder.Save(file);
    }

    private static IEnumerable<DependencyObject> AllDescendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in AllDescendants(child))
            {
                yield return nested;
            }
        }
    }
}
