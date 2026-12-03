using Bunit;
using FluentAssertions;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using Xunit;

namespace HotelPOS.Client.Tests;

// Phase 16/17 (windowed menu): a long menu is drawn a few rows at a time instead of "Show more".
public sealed partial class WaiterScreensTests
{
    private static MenuDto BigMenu(int dishes) => new()
    {
        Version = 3,
        Categories = new[] { new MenuCategoryDto(1, "Mains", 1) },
        Items = Enumerable.Range(1, dishes)
            .Select(i => new MenuEntryDto { Id = 1000 + i, CategoryId = 1, Name = $"Dish {i:D4}", Code = $"D{i}", Price = 100m + i, IsAvailable = true, SortOrder = i })
            .ToArray(),
    };

    private static RouteHandler BigMenuHandler(int dishes) => new()
    {
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => BigMenu(dishes),
            ("GET", "/api/tables/5") => new TableDetailDto { Table = new TableDto { Id = 5, Code = "T05", Status = TableStatus.Occupied, GuestCount = 4 } },
            _ => null,
        },
    };

    [Fact]
    public async Task Builder_ALongMenu_IsWindowed_NotPagedWithShowMore()
    {
        var page = await RenderBuilderAsync(BigMenuHandler(600));

        var grid = page.Find("[data-testid=menu-grid]");
        var drawn = grid.QuerySelectorAll("button.item-card").Length;
        drawn.Should().BeGreaterThan(0).And.BeLessThan(200, "only the rows near the viewport are built, not all 600 dishes");
        grid.QuerySelectorAll(".items-row").Length.Should().BeGreaterThan(0);
        grid.QuerySelectorAll(".items-row").Should().OnlyContain(row => row.QuerySelectorAll("button.item-card").Length >= 1);
        page.FindAll("button").Where(b => b.TextContent.Contains("Show more", StringComparison.OrdinalIgnoreCase)).Should().BeEmpty("the window replaced the Show more button");
        grid.GetAttribute("style").Should().Contain("--menu-row-h").And.Contain("--menu-cols", "the row height and column count come from the page, so C# and CSS cannot drift");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Builder_Search_FindsADishFarDownALongMenu()
    {
        var page = await RenderBuilderAsync(BigMenuHandler(600));
        page.FindAll("button.item-card").Any(c => c.TextContent.Contains("Dish 0600")).Should().BeFalse("it is far below the window");

        page.Find("#menu-search").Input("Dish 0600");

        page.WaitForAssertion(() => page.FindAll("button.item-card").Should().ContainSingle(c => c.TextContent.Contains("Dish 0600")));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Builder_ASmallMenu_ShowsEveryDish()
    {
        var page = await RenderBuilderAsync(BigMenuHandler(6));

        page.FindAll("button.item-card").Should().HaveCount(6);
        await StopRealtimeAsync();
    }
}
