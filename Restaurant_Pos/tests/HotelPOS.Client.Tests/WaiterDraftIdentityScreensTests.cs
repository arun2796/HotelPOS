using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Phase 6 Task 1 on the phone: the builder keeps one draft per customer, per user, per target (DRF-001/004/007, RT-010).</summary>
public sealed partial class WaiterScreensTests
{
    private static WebDraftLine DraftLine(int menuItemId, string name) =>
        new() { MenuItemId = menuItemId, Name = name, UnitPrice = 50m, Quantity = 1 };

    private Task SeedDraftAsync(WebDraft draft) => Services.GetRequiredService<DraftStore>().SaveAsync(draft).AsTask();

    private async Task AddButterNaanAsync(IRenderedComponent<OrderBuilderPage> page)
    {
        await page.InvokeAsync(() => page.FindAll("button.chip-btn").Single(c => c.TextContent == "Breads").Click());
        await page.InvokeAsync(() => page.FindAll("button.item-card")[0].Click());
        if (page.FindAll("[data-testid=options-confirm]").FirstOrDefault() is { } confirm)
        {
            await page.InvokeAsync(() => confirm.Click());
        }
    }

    // Query values reach the page through the URL, as they do on the phone.
    private void OpenWithQuery(string path, params (string Key, string? Value)[] query)
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo(nav.GetUriWithQueryParameters(nav.ToAbsoluteUri(path).ToString(), query.ToDictionary(q => q.Key, q => (object?)q.Value)));
    }

    private async Task<IRenderedComponent<OrderBuilderPage>> RenderTakeawayAsync(Guid? draftId = null, string type = "takeaway")
    {
        OpenWithQuery("orders/new", ("type", type), ("draft", draftId?.ToString()));
        var page = RenderComponent<OrderBuilderPage>();
        page.WaitForAssertion(() => page.FindAll("button.item-card").Should().NotBeEmpty());
        await Task.Delay(500);
        return page;
    }

    [Fact]
    public async Task TwoTakeawayBuilders_KeepSeparateDrafts_NeitherRestoresTheOthersItems()
    {
        AddPageServices(await WaiterAsync(), MenuHandler());
        var first = await RenderTakeawayAsync();
        await AddButterNaanAsync(first);
        var second = await RenderTakeawayAsync();

        second.FindAll(".banner.info").Should().BeEmpty();
        await AddButterNaanAsync(second);
        await AddButterNaanAsync(second);

        var drafts = await Services.GetRequiredService<DraftStore>().ListAsync(Me);
        drafts.Should().HaveCount(2).And.OnlyContain(d => d.Key.Kind == DraftKind.Takeaway);
        drafts.Select(d => d.ItemCount).OrderBy(n => n).Should().Equal(1, 2);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ATakeawayDraft_IsFoundAgainByItsId()
    {
        AddPageServices(await WaiterAsync(), MenuHandler());
        var id = Guid.NewGuid();
        await SeedDraftAsync(new WebDraft
        {
            Key = DraftKey.Takeaway(Me, id), OrderType = OrderType.Takeaway, Lines = new[] { DraftLine(20, "Butter Naan") },
        });

        var page = await RenderTakeawayAsync(id);

        page.Find(".banner.info").TextContent.Should().Contain("restored");
        page.Find("[data-testid=cart-review]").Should().NotBeNull();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task DeliveryDraft_SurvivesReload_WithTheCustomerAndAddress()
    {
        AddPageServices(await WaiterAsync(), MenuHandler());
        var id = Guid.NewGuid();
        await SeedDraftAsync(new WebDraft
        {
            Key = DraftKey.Delivery(Me, id), OrderType = OrderType.Delivery, CustomerName = "Meena", CustomerPhone = "9876543210", DeliveryAddress = "12 Lake Road",
            Lines = new[] { DraftLine(20, "Butter Naan") },
        });

        var page = await RenderTakeawayAsync(id, "delivery");

        page.Find("[data-testid=open-delivery-details]").TextContent.Should().Contain("Meena").And.Contain("9876543210");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ADraftOfAnotherUser_IsNotRestored_AndNotTouched()
    {
        AddPageServices(await WaiterAsync(), MenuHandler());
        var theirs = DraftKey.DineInNew(99, 5);
        await SeedDraftAsync(new WebDraft { Key = theirs, TableId = 5, Lines = new[] { DraftLine(20, "Butter Naan") } });

        var page = await RenderBuilderAsyncOnTable5();

        page.FindAll(".banner.info").Should().BeEmpty("waiter 99's cart is not waiter 7's");
        (await Services.GetRequiredService<DraftStore>().LoadAsync(theirs))!.Lines.Should().ContainSingle();
        await StopRealtimeAsync();
    }

    private async Task<IRenderedComponent<OrderBuilderPage>> RenderBuilderAsyncOnTable5(string? chairs = null, string? bill = null)
    {
        OpenWithQuery("tables/5/order", ("chairs", chairs), ("bill", bill));
        var page = RenderComponent<OrderBuilderPage>(p => p.Add(x => x.TableId, 5));
        page.WaitForAssertion(() => page.FindAll("button.item-card").Should().NotBeEmpty());
        await Task.Delay(500);
        return page;
    }

    // DRF-007: the table route resolves the table's one order after it loads; the draft is saved and found under that order.
    [Fact]
    public async Task ResolvedAppendDraft_IsRestoredAfterReload()
    {
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/menu") => Menu,
                ("GET", "/api/tables/5") => Table5(TableStatus.Preparing, 1),
                ("GET", "/api/orders/1") => Detail(OrderStatus.Preparing, true),
                _ => null,
            },
        };
        AddPageServices(await WaiterAsync(), handler);
        await SeedDraftAsync(new WebDraft { Key = DraftKey.DineInAppend(Me, 5, 1), TableId = 5, OrderId = 1, Lines = new[] { DraftLine(20, "Butter Naan") } });

        var page = await RenderBuilderAsyncOnTable5();

        page.Find(".banner.info").TextContent.Should().Contain("restored");
        await StopRealtimeAsync();
    }

    // The flagship wrong-customer case: Bill A's unsent cart must not turn up in Bill B's builder at the same table.
    [Fact]
    public async Task TwoPartiesAtOneTable_GetTheirOwnBillLetterAndTheirOwnDraft()
    {
        var chairs = Enumerable.Range(1, 4).Select(n => new ChairDto { Id = 50 + n, TableId = 5, Number = n, Status = ChairStatus.Free }).ToList();
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/menu") => Menu,
                ("GET", "/api/tables/5") => new TableDetailDto
                {
                    Table = new TableDto
                    {
                        Id = 5, Code = "T05", Capacity = 4, Status = TableStatus.Available, Chairs = chairs,
                        BillLetters = new[] { "A", "B", "C", "D" }.Select(l => new BillLetterDto { Letter = l, State = BillLetterState.Free }).ToList(),
                    },
                },
                _ => null,
            },
        };
        AddPageServices(await WaiterAsync(), handler);
        await SeedDraftAsync(new WebDraft
        {
            Key = DraftKey.DineInNew(Me, 5, "A"), TableId = 5, BillLetter = "A", ChairIds = new[] { 51, 52 }, Lines = new[] { DraftLine(10, "Chicken Biryani") },
        });

        var billB = await RenderBuilderAsyncOnTable5(chairs: "3,4");

        billB.FindAll(".banner.info").Should().BeEmpty("chairs 3-4 are another party; bill A's cart is not theirs");
        billB.Find("[data-testid=lock-chairs-btn]").TextContent.Should().Contain("Bill B", "the second party gets the next free bill letter");
        // Client UAT 2026-12-11: a dish waits for the chairs to be locked on the server, so nothing can land in bill A's cart either.
        await AddButterNaanAsync(billB);
        var store = Services.GetRequiredService<DraftStore>();
        (await store.LoadAsync(DraftKey.DineInNew(Me, 5, "A")))!.Lines.Single().Name.Should().Be("Chicken Biryani");
        (await store.ListAsync(Me)).Should().ContainSingle("bill B has nothing until its chairs are locked");
        await StopRealtimeAsync();

        // Opening the same chairs again resumes that party's draft instead of starting a third.
        var again = await RenderBuilderAsyncOnTable5(chairs: "1,2");
        again.Find(".banner.info").TextContent.Should().Contain("restored");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ALegacyDraft_IsRestoredWithTheCheckBeforeSendingNotice()
    {
        AddPageServices(await WaiterAsync(), MenuHandler());
        _storage.Items["hotelpos.draft.5"] = JsonSerializer.Serialize(new WebDraft
        {
            TableId = 5, Guests = 2, Lines = new[] { DraftLine(20, "Butter Naan") },
        }, PosJson.Options);

        var page = await RenderBuilderAsyncOnTable5();

        page.Find("[data-testid=draft-needs-review]").TextContent.Should().Be("Recovered draft — check before sending");
        await AddButterNaanAsync(page);
        page.FindAll("[data-testid=draft-needs-review]").Should().BeEmpty("the waiter changed it: it is theirs now");
        await StopRealtimeAsync();
    }
}
