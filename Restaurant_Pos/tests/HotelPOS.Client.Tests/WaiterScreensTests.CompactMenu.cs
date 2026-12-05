using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

// Android audit (items 1-2): a picture that fails never shows a broken-image glyph, the menu rows take the height the CSS reports,
// and a dish already in the order shows a − n + stepper on its card.
public sealed partial class WaiterScreensTests
{
    private static MenuDto DemoMenu() => new()
    {
        Version = 4,
        Categories = new[] { new MenuCategoryDto(1, "Mains", 1), new MenuCategoryDto(2, "Breads", 2) },
        Items = new[]
        {
            new MenuEntryDto { Id = 10, CategoryId = 1, Name = "Chicken Biryani", Code = "CB1", Price = 260m, IsAvailable = true, SortOrder = 1, ImageUrl = "/images/menu/missing-cb1.jpg" },
            new MenuEntryDto { Id = 11, CategoryId = 1, Name = "Mutton Biryani", Code = "MB1", Price = 340m, IsAvailable = true, SortOrder = 2, ImageUrl = "/images/menu/missing-mb1.jpg" },
            new MenuEntryDto { Id = 12, CategoryId = 1, Name = "Paneer Butter Masala", Code = "PB1", Price = 220m, IsAvailable = true, SortOrder = 3, StockMode = StockTrackingMode.Exact, StockRemaining = 6 },
            new MenuEntryDto { Id = 13, CategoryId = 1, Name = "Veg Fried Rice", Code = "VF1", Price = 180m, IsAvailable = true, SortOrder = 4 },
            new MenuEntryDto { Id = 14, CategoryId = 1, Name = "Chicken 65", Code = "C65", Price = 240m, IsAvailable = false, SortOrder = 5 },
            new MenuEntryDto { Id = 15, CategoryId = 1, Name = "Masala Chai", Code = "MC1", Price = 30m, IsAvailable = true, SortOrder = 6 },
            new MenuEntryDto { Id = 16, CategoryId = 1, Name = "Gobi Manchurian Dry", Code = "GM1", Price = 190m, IsAvailable = true, SortOrder = 7 },
            new MenuEntryDto { Id = 17, CategoryId = 1, Name = "Curd Rice", Code = "CR1", Price = 120m, IsAvailable = true, SortOrder = 8 },
            new MenuEntryDto { Id = 20, CategoryId = 2, Name = "Butter Naan", Code = "BN1", Price = 50m, IsAvailable = true, SortOrder = 1 },
        },
    };

    private static RouteHandler DemoMenuHandler() => new()
    {
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => DemoMenu(),
            ("GET", "/api/tables/5") => new TableDetailDto { Table = new TableDto { Id = 5, Code = "T05", Status = TableStatus.Occupied, GuestCount = 4 } },
            _ => null,
        },
    };

    private async Task AddFromCardAsync(IRenderedComponent<OrderBuilderPage> page, string dish)
    {
        await page.InvokeAsync(() => page.FindAll("button.item-card").Single(c => c.TextContent.Contains(dish)).Click());
        page.WaitForAssertion(() => page.Find("[data-testid=options-confirm]").Should().NotBeNull());
        await page.InvokeAsync(() => page.Find("[data-testid=options-confirm]").Click());
        page.WaitForAssertion(() => page.FindAll("[data-testid=options-confirm]").Should().BeEmpty());
    }

    private static AngleSharp.Dom.IElement CardOf(IRenderedComponent<OrderBuilderPage> page, string dish) =>
        page.FindAll(".item-wrap").Single(w => w.QuerySelector(".item-name")!.TextContent == dish);

    [Fact]
    public async Task Builder_APictureThatFails_FallsBackToInitials_NeverABrokenImage()
    {
        var page = await RenderBuilderAsync(DemoMenuHandler());

        var box = CardOf(page, "Chicken Biryani").QuerySelector(".item-img")!;
        box.ClassList.Should().Contain("has-img");
        box.GetAttribute("data-initials").Should().Be("CB", "the initials are drawn under the picture and show when it fails");
        var img = box.QuerySelector("img")!;
        img.GetAttribute("onerror").Should().Contain("this.hidden=true", "a failed load hides the <img> instead of showing the broken-image glyph");
        img.GetAttribute("alt").Should().BeEmpty();
        CardOf(page, "Veg Fried Rice").QuerySelector(".item-initials")!.TextContent.Should().Be("VF", "no picture: the initials placeholder");
        CardOf(page, "Veg Fried Rice").QuerySelector("img").Should().BeNull();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Builder_RowHeightAndColumns_ComeFromTheCss_SoTheVirtualRowsMatchTheCompactPhoneRows()
    {
        JSInterop.Setup<MenuGridLayout>("hotelposMenuGrid.watch", _ => true).SetResult(new MenuGridLayout(1, 72));
        var page = await RenderBuilderAsync(DemoMenuHandler());

        page.WaitForAssertion(() => page.Find("[data-testid=menu-grid]").GetAttribute("style").Should().Contain("--menu-row-h:72px").And.Contain("--menu-cols:1"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Builder_ADishInTheOrder_ShowsAStepperOnItsCard_PlusAndMinusChangeTheLine()
    {
        var page = await RenderBuilderAsync(DemoMenuHandler());
        CardOf(page, "Masala Chai").QuerySelector("[data-testid=item-qty]").Should().BeNull("not in the order yet: the round + shows");
        CardOf(page, "Masala Chai").QuerySelector(".item-add").Should().NotBeNull();

        await AddFromCardAsync(page, "Masala Chai");
        page.WaitForAssertion(() => CardOf(page, "Masala Chai").QuerySelector("[data-testid=item-qty-value]")!.TextContent.Should().Be("1"));
        CardOf(page, "Masala Chai").QuerySelector(".item-add").Should().BeNull("the stepper replaces the round +");

        await page.InvokeAsync(() => page.Find(".item-wrap.in-cart [data-testid=item-qty-more]").Click());
        page.WaitForAssertion(() => CardOf(page, "Masala Chai").QuerySelector("[data-testid=item-qty-value]")!.TextContent.Should().Be("2"));
        page.FindAll("[data-testid=options-confirm]").Should().BeEmpty("+ on a dish with one line adds one more of it, no sheet");
        page.Find("[data-testid=cart-bar]").TextContent.Should().Contain("2 items").And.Contain("₹60.00");

        await page.InvokeAsync(() => page.Find(".item-wrap.in-cart [data-testid=item-qty-less]").Click());
        page.WaitForAssertion(() => CardOf(page, "Masala Chai").QuerySelector("[data-testid=item-qty-value]")!.TextContent.Should().Be("1"));
        await page.InvokeAsync(() => page.Find(".item-wrap.in-cart [data-testid=item-qty-less]").Click());
        page.WaitForAssertion(() => CardOf(page, "Masala Chai").QuerySelector("[data-testid=item-qty]").Should().BeNull("the last one is gone: the line is removed"));
        page.Find("[data-testid=cart-review]").HasAttribute("disabled").Should().BeTrue();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Builder_ADishOnTwoLines_MinusOpensTheReview_InsteadOfGuessingWhichLine()
    {
        var page = await RenderBuilderAsync(DemoMenuHandler());
        await AddFromCardAsync(page, "Curd Rice");
        await page.InvokeAsync(() => page.FindAll("button.item-card").Single(c => c.TextContent.Contains("Curd Rice")).Click());
        page.Find("[data-testid=item-note]").Change("No onion");
        await page.InvokeAsync(() => page.Find("[data-testid=options-confirm]").Click());
        page.WaitForAssertion(() => CardOf(page, "Curd Rice").QuerySelector("[data-testid=item-qty-value]")!.TextContent.Should().Be("2"));

        await page.InvokeAsync(() => page.Find(".item-wrap.in-cart [data-testid=item-qty-less]").Click());

        page.WaitForAssertion(() => page.Find(".sheet").Should().NotBeNull("the review lists both lines, each with its own stepper"));
        CardOf(page, "Curd Rice").QuerySelector("[data-testid=item-qty-value]")!.TextContent.Should().Be("2", "nothing was taken off yet");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_OrderBuilder_PhoneCompact()
    {
        JSInterop.Setup<MenuGridLayout>("hotelposMenuGrid.watch", _ => true).SetResult(new MenuGridLayout(1, 72));
        var page = await RenderBuilderAsync(DemoMenuHandler());
        await AddFromCardAsync(page, "Chicken Biryani");
        await AddFromCardAsync(page, "Masala Chai");
        await page.InvokeAsync(() => CardOf(page, "Masala Chai").QuerySelector("[data-testid=item-qty-more]")!.Click());
        page.WaitForAssertion(() => CardOf(page, "Masala Chai").QuerySelector("[data-testid=item-qty-value]")!.TextContent.Should().Be("2"));
        LayoutExport.Save("waiter-order-builder-phone", page.Markup);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_OrderBuilder_Tablet()
    {
        var viewport = new ViewportState();
        viewport.Apply(1280);
        Services.AddSingleton(viewport);
        JSInterop.Setup<MenuGridLayout>("hotelposMenuGrid.watch", _ => true).SetResult(new MenuGridLayout(4, 176));
        var page = await RenderBuilderAsync(DemoMenuHandler());
        await AddFromCardAsync(page, "Chicken Biryani");
        await AddFromCardAsync(page, "Masala Chai");
        LayoutExport.Save("waiter-order-builder-tablet", page.Markup);
        await StopRealtimeAsync();
    }
}
