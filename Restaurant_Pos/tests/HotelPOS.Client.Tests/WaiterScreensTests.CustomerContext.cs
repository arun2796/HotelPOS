using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

// Android fa: once the party's chairs are settled the order builder shows one customer line instead of the full chair picker
// (which pushed the dishes below the fold on a phone); the picker opens on demand. Money on the waiter screens reads "₹220.00".
public sealed partial class WaiterScreensTests
{
    private static ChairDto T04Chair(int number, ChairStatus status, int? orderId = null, string? letter = null) =>
        new() { Id = 40 + number, TableId = 5, TableCode = "T04", Number = number, Status = status, ActiveOrderId = orderId, ActiveOrderNumber = orderId is null ? null : 1013, BillLetter = letter, WaiterName = orderId is null ? null : "Arun" };

    private static TableDto T04(params ChairDto[] chairs) => new()
    {
        Id = 5, Code = "T04", SectionName = "Ground Floor", Capacity = chairs.Length, Status = chairs.Any(c => c.ActiveOrderId is not null) ? TableStatus.Preparing : TableStatus.Available,
        CurrentOrderId = chairs.FirstOrDefault(c => c.ActiveOrderId is not null)?.ActiveOrderId, Chairs = chairs, RowVersion = "TRV",
        BillLetters = new[] { "A", "B", "C", "D" }.Select(l => new BillLetterDto
        {
            Letter = l,
            State = l == "A" && chairs.Any(c => c.ActiveOrderId is not null) ? BillLetterState.Mine : BillLetterState.Free,
            OrderId = l == "A" ? chairs.FirstOrDefault(c => c.ActiveOrderId is not null)?.ActiveOrderId : null,
        }).ToList(),
    };

    // Table T04, Bill A, chairs 1 and 2, order #1013: the live-android-draft-restored-after-fix screenshot.
    private static RouteHandler OrderOnChairsHandler(TableDto? table = null, MenuDto? menu = null) => new()
    {
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => menu ?? Menu,
            ("GET", "/api/tables/5") => new TableDetailDto
            {
                Table = table ?? T04(T04Chair(1, ChairStatus.Occupied, 13, "A"), T04Chair(2, ChairStatus.Occupied, 13, "A"), T04Chair(3, ChairStatus.Free), T04Chair(4, ChairStatus.Free)),
            },
            ("GET", "/api/orders/13") => new OrderDetailDto
            {
                Id = 13, OrderNumber = 1013, TableId = 5, TableCode = "T04", BillLetter = "A", ChairNumbers = new[] { 1, 2 }, GuestCount = 2,
                Status = OrderStatus.Preparing, CanModify = true, WaiterId = Me, WaiterName = "Arun", RowVersion = "RV",
            },
            _ => null,
        },
    };

    private static RouteHandler FreeChairsHandler(MenuDto? menu = null) => new()
    {
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => menu ?? Menu,
            ("GET", "/api/tables/5") => new TableDetailDto { Table = T04(T04Chair(1, ChairStatus.Free), T04Chair(2, ChairStatus.Free), T04Chair(3, ChairStatus.Free), T04Chair(4, ChairStatus.Free)) },
            _ => null,
        },
    };

    [Fact]
    public async Task Context_AnOrderOnChairs_ShowsOneCustomerLine_AndNoChairPicker()
    {
        var page = await RenderBuilderAsync(OrderOnChairsHandler(), orderId: 13);

        page.Find("[data-testid=order-context-text]").TextContent.Should().Be("T04 · Bill A · Chairs 1, 2 · 2 guests · Dine-in · #1013");
        page.FindAll("[data-testid=chair-picker]").Should().BeEmpty("the chairs are settled; the picker only opens on demand");
        page.FindAll("[data-testid=chair-picker-panel]").Should().BeEmpty();
        page.Find("[data-testid=order-context-chairs]").TextContent.Trim().Should().Be("Dish for chair", "on an existing order the chairs only tag dishes; Add guests seats people");
        page.Find("[data-testid=order-context-chairs]").GetAttribute("aria-expanded").Should().Be("false");
        page.Find("[data-testid=item-dine-in]").Should().NotBeNull("the Dine-in / Parcel switch of a continued order stays");

        // The customer line comes before the search, the chips and the menu.
        var markup = page.Markup;
        markup.IndexOf("data-testid=\"order-context\"", StringComparison.Ordinal).Should().BeLessThan(markup.IndexOf("id=\"menu-search\"", StringComparison.Ordinal));
        markup.IndexOf("id=\"menu-search\"", StringComparison.Ordinal).Should().BeLessThan(markup.IndexOf("data-testid=\"menu-grid\"", StringComparison.Ordinal));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Context_ANewOrderWithoutChairs_KeepsTheChairPicker()
    {
        var page = await RenderBuilderAsync(FreeChairsHandler());

        page.FindAll("[data-testid=order-context]").Should().BeEmpty("this party has not picked its chairs yet");
        page.Find("[data-testid=chair-picker]").Should().NotBeNull();
        page.Find("[data-testid=chair-select-hint]").TextContent.Should().Contain("Select free chair(s)");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Context_ChairsButton_OpensThePickerInPlace_AndDoneOrBackFoldsItAgain()
    {
        var page = await RenderBuilderAsync(OrderOnChairsHandler(), orderId: 13);
        var shell = Services.GetRequiredService<ShellState>();

        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());

        page.Find("[data-testid=order-context] [data-testid=chair-picker]").Should().NotBeNull("the picker opens inside the customer line");
        page.FindAll("[data-testid=bill-letter-btn]").Select(b => b.GetAttribute("data-bill-letter")).Should().Equal("A", "B", "C", "D");
        page.FindAll("[data-testid=bill-letter-btn][data-selected=true]").Select(b => b.GetAttribute("data-bill-letter")).Should().Equal(new[] { "A" }, "the order's own bill is marked, not the next free letter");
        page.Find("[data-testid=chair-order-hint]").TextContent.Should().Contain("Tap one of this order's chairs to tag a dish.");
        page.Find("[data-testid=order-context-chairs]").GetAttribute("aria-expanded").Should().Be("true");
        page.Find("[data-testid=order-context-chairs]").TextContent.Trim().Should().Be("Done");

        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());
        page.FindAll("[data-testid=chair-picker]").Should().BeEmpty();
        shell.BackDepth.Should().Be(0, "a folded picker is not on the Back stack");

        // Hardware Back folds an open picker before it leaves the page.
        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());
        shell.BackDepth.Should().Be(1);
        (await page.InvokeAsync(() => shell.HandleBackAsync())).Should().BeTrue();
        page.WaitForAssertion(() => page.FindAll("[data-testid=chair-picker]").Should().BeEmpty());
        page.Find("[data-testid=order-context-text]").TextContent.Should().Contain("Chairs 1, 2");
        await StopRealtimeAsync();
    }

    [Fact]
    // Client UAT 2026-12-10: the picker no longer folds on the first tap (several chairs may be picked); Done folds it.
    public async Task Context_TaggingAChair_ThenDone_FoldsThePicker_AndTheLineNamesTheChair_UntilCleared()
    {
        var page = await RenderBuilderAsync(OrderOnChairsHandler(), orderId: 13);
        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());

        await page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]").Single(n => n.GetAttribute("data-chair-number") == "2").Click());

        page.FindAll("[data-testid=chair-picker]").Should().ContainSingle("the picker stays open after the first tap");
        await page.InvokeAsync(() => page.Find("[data-testid=serving-done]").Click());
        page.FindAll("[data-testid=chair-picker]").Should().BeEmpty();
        page.Find("[data-testid=order-context-tag]").TextContent.Should().Contain("Next dishes for T04-C2");
        await AddButterNaanAsync(page);
        Services.GetRequiredService<ToastService>().Items.Should().Contain(t => t.Text.Contains("for T04-C2"));

        await page.InvokeAsync(() => page.Find("[data-testid=order-context-tag-clear]").Click());
        page.FindAll("[data-testid=order-context-tag]").Should().BeEmpty();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Context_ServingTwoChairs_StaysOpen_NamesBoth_AndTheDishIsOneLine_WholePartyClears()
    {
        var page = await RenderBuilderAsync(OrderOnChairsHandler(), orderId: 13);
        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());
        page.Find("[data-testid=serving-bar-text]").TextContent.Should().Contain("Whole party");

        await page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]").Single(n => n.GetAttribute("data-chair-number") == "1").Click());
        await page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]").Single(n => n.GetAttribute("data-chair-number") == "2").Click());

        page.FindAll("[data-testid=chair-node][data-item-target=true]").Select(n => n.GetAttribute("data-chair-number")).Should().BeEquivalentTo("1", "2");
        page.Find("[data-testid=serving-bar-text]").TextContent.Should().Contain("T04-C1, T04-C2");
        page.Find("[data-testid=serving-done]").TextContent.Should().Contain("2 chairs");
        // A free chair is not the party's: tapping it never makes it a serving chair, and seating never changes here.
        await page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]").Single(n => n.GetAttribute("data-chair-number") == "3").Click());
        page.FindAll("[data-testid=chair-node][data-item-target=true]").Should().HaveCount(2);

        await page.InvokeAsync(() => page.Find("[data-testid=serving-done]").Click());
        await AddButterNaanAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=cart-review]").Click());
        var line = page.Find("[data-testid=cart-line]");
        line.QuerySelector("[data-testid=line-serving]")!.TextContent.Should().Be("For T04-C1, T04-C2");
        page.FindAll("[data-testid=cart-line]").Should().ContainSingle("two chairs share one line; nothing is doubled");

        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());
        await page.InvokeAsync(() => page.Find("[data-testid=serving-whole-party]").Click());
        page.Find("[data-testid=serving-bar-text]").TextContent.Should().Contain("Whole party");
        page.FindAll("[data-testid=chair-node][data-item-target=true]").Should().BeEmpty();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Context_ANewPartysChairs_FoldIntoTheLineOnDone_AndChangeReopensThePicker()
    {
        var page = await RenderBuilderAsync(FreeChairsHandler());
        page.FindAll("[data-testid=chair-picker-done]").Should().BeEmpty("nothing picked yet");

        await page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]")[0].Click());
        await page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]")[1].Click());
        await page.InvokeAsync(() => page.Find("[data-testid=chair-picker-done]").Click());

        page.FindAll("[data-testid=chair-picker]").Should().BeEmpty();
        page.Find("[data-testid=order-context-text]").TextContent.Should().Be("T04 · Chairs 1, 2 · 2 guests · Dine-in");
        page.Find("[data-testid=order-context-chairs]").TextContent.Trim().Should().Be("Change");

        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());
        page.FindAll("[data-testid=chair-node]").Where(n => n.GetAttribute("aria-pressed") == "true").Should().HaveCount(2, "the picked chairs stay picked");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Context_ChairsFromTheTableScreen_AreSettled_SoTheLineShowsAtOnce()
    {
        AddPageServices(await WaiterAsync(), FreeChairsHandler());
        var page = await RenderBuilderAsyncOnTable5(chairs: "3,4");

        page.FindAll("[data-testid=chair-picker]").Should().BeEmpty();
        page.Find("[data-testid=order-context-text]").TextContent.Should().Contain("T04").And.Contain("Chairs 3, 4").And.Contain("2 guests");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Context_JoinedTables_NameTheGroup()
    {
        var table = T04(T04Chair(1, ChairStatus.Occupied, 13, "A"), T04Chair(2, ChairStatus.Occupied, 13, "A")) with
        {
            TableGroupId = 1, GroupTableCodes = new[] { "T04", "T12" }, IsGroupPrimary = true, GroupOrderNumber = 1013,
        };
        var page = await RenderBuilderAsync(OrderOnChairsHandler(table), orderId: 13);

        page.Find("[data-testid=order-context-text] b").TextContent.Should().Be("T04+T12 · Group G1");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task CartBar_AndMenuPrices_ShowRupees()
    {
        var page = await RenderBuilderAsync(MenuHandler());
        await AddButterNaanAsync(page);

        page.Find("[data-testid=cart-bar] .cart-total").TextContent.Should().Be("₹50.00");
        page.FindAll("button.item-card .price").Select(p => p.TextContent).Should().Contain("₹50.00");
        await StopRealtimeAsync();
    }

    [Theory]
    [InlineData(220, "₹220.00")]
    [InlineData(1150, "₹1,150.00")]
    [InlineData(123456.5, "₹1,23,456.50")]
    [InlineData(0, "₹0.00")]
    [InlineData(-27, "-₹27.00")]
    public void Rupees_FormatsLikeTheDesktop(decimal amount, string expected) => Rupees.Format(amount).Should().Be(expected);

    // Hardware Back from the builder goes to the table; the unsent items are kept and come back when the waiter returns.
    [Fact]
    public async Task Back_FromTheBuilder_KeepsTheUnsentItems_ForTheNextVisit()
    {
        var page = await RenderBuilderAsync(MenuHandler());
        await AddButterNaanAsync(page);
        var shell = Services.GetRequiredService<ShellState>();
        shell.BackHref.Should().Be("tables/5");
        (await page.InvokeAsync(() => shell.HandleBackAsync())).Should().BeFalse("nothing is open, so Back walks to the table");
        await StopRealtimeAsync();
        DisposeComponents();

        var again = RenderComponent<OrderBuilderPage>(p => p.Add(x => x.TableId, 5));
        again.WaitForAssertion(() => again.Find(".banner.info").TextContent.Should().Contain("restored"));
        again.Find("[data-testid=cart-bar]").TextContent.Should().Contain("1 item").And.Contain("₹50.00");
        await StopRealtimeAsync();
    }
}

// Layout export for the Android screenshots (tools/layout-audit, shots.mjs): the continued order with its customer line and one
// unsent dish, and a new party that still picks chairs.
public sealed partial class WaiterScreensTests
{
    [Fact]
    public async Task LayoutExport_OrderBuilderContinueOnChairs()
    {
        JSInterop.Setup<MenuGridLayout>("hotelposMenuGrid.watch", _ => true).SetResult(new MenuGridLayout(1, 72)); // the phone: one column of compact rows
        var page = await RenderBuilderAsync(OrderOnChairsHandler(menu: DemoMenu()), orderId: 13);
        await AddFromCardAsync(page, "Chicken Biryani");
        LayoutExport.Save("waiter-order-builder-continue", page.Markup);
        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());
        LayoutExport.Save("waiter-order-builder-continue-chairs-open", page.Markup);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_OrderBuilderNewPartyPicksChairs()
    {
        JSInterop.Setup<MenuGridLayout>("hotelposMenuGrid.watch", _ => true).SetResult(new MenuGridLayout(1, 72));
        var page = await RenderBuilderAsync(FreeChairsHandler(DemoMenu()));
        LayoutExport.Save("waiter-order-builder-new-party", page.Markup);
        await StopRealtimeAsync();
    }
}
