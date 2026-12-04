using System.Net;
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

/// <summary>Phase 6 Task 3 (RT-002, DRF-006, ORD-009): hold and send have their own keys; a send that may have reached the server is shown as such.</summary>
public sealed partial class WaiterScreensTests
{
    private static HttpResponseMessage Refusal(string code, string message) => new((HttpStatusCode)422)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { success = false, message, errors = new[] { new { code, message } } }),
            System.Text.Encoding.UTF8, "application/json"),
    };

    private RouteHandler HoldHandler(Func<bool> offline, OrderDetailDto? byKey = null) => new()
    {
        Raw = r => offline() && r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/orders" ? throw new HttpRequestException("offline") : null,
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => Menu,
            ("GET", "/api/tables/5") => new TableDetailDto { Table = new TableDto { Id = 5, Code = "T05", Status = TableStatus.Occupied, GuestCount = 2 } },
            ("GET", var path) when path.StartsWith("/api/orders/by-key/", StringComparison.Ordinal) => byKey,
            ("POST", "/api/orders") => new OrderDetailDto { Id = 1, OrderNumber = 1005, TableId = 5, Status = OrderStatus.Submitted },
            ("POST", "/api/orders/9/submit") => new OrderDetailDto { Id = 9, OrderNumber = 1009, TableId = 5, Status = OrderStatus.Submitted },
            _ => null,
        },
    };

    private static IReadOnlyList<string> KeysOfPosts(RouteHandler handler, string call) =>
        handler.Calls.Select((c, i) => (c, i)).Where(x => x.c == call).Select(x => handler.Keys[x.i]).ToList();

    private async Task OpenReviewAsync(IRenderedComponent<OrderBuilderPage> page)
    {
        if (page.FindAll("[data-testid=send]").Count == 0)
        {
            await page.InvokeAsync(() => page.Find("[data-testid=cart-review]").Click());
        }
    }

    private async Task HoldAsync(IRenderedComponent<OrderBuilderPage> page)
    {
        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=save-draft]").Click());
    }

    private async Task SendFromReviewAsync(IRenderedComponent<OrderBuilderPage> page)
    {
        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());
    }

    [Fact]
    public async Task HoldThenSend_UseDifferentKeys()
    {
        var offline = true;
        var handler = HoldHandler(() => offline);
        var page = await RenderBuilderAsync(handler);
        await AddButterNaanAsync(page);

        await HoldAsync(page);
        var holdKey = KeysOfPosts(handler, "POST /api/orders").Distinct().Single();
        offline = false;
        await SendFromReviewAsync(page);

        var sendKeys = KeysOfPosts(handler, "POST /api/orders").Where(k => k != holdKey).Distinct().ToList();
        sendKeys.Should().ContainSingle("the send is its own operation; it never replays the hold's key");
        handler.Calls.Should().Contain($"GET /api/orders/by-key/{holdKey}", "the unknown hold is looked up before anything is sent");
        var sent = handler.Calls.Select((c, i) => (c, i)).Last(x => x.c == "POST /api/orders").i;
        JsonSerializer.Deserialize<CreateOrderRequest>(handler.Bodies[sent], PosJson.Options)!.Submit.Should().BeTrue();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task HoldThenSend_UnknownHoldOutcome_SubmitsTheHeldOrderOnce()
    {
        var offline = true;
        var handler = HoldHandler(() => offline, byKey: new OrderDetailDto { Id = 9, OrderNumber = 1009, TableId = 5, Status = OrderStatus.Draft });
        var page = await RenderBuilderAsync(handler);
        await AddButterNaanAsync(page);
        await HoldAsync(page);
        offline = false;

        await SendFromReviewAsync(page);

        handler.Calls.Should().ContainSingle(c => c == "POST /api/orders/9/submit", "the order the hold created is the one that is sent");
        handler.Bodies.Where((b, i) => handler.Calls[i] == "POST /api/orders")
            .Should().OnlyContain(b => !JsonSerializer.Deserialize<CreateOrderRequest>(b, PosJson.Options)!.Submit, "no second order is created");
        _storage.Items.Keys.Should().NotContain(k => k.StartsWith("hotelpos.draft", StringComparison.Ordinal));
        await StopRealtimeAsync();
    }

    private static WebDraft WaitingDraft(Guid key) => new()
    {
        Key = DraftKey.DineInNew(Me, 5), TableId = 5, TableCode = "T05", PendingKey = key,
        PendingRequest = JsonSerializer.Serialize(new CreateOrderRequest
        {
            TableId = 5, GuestCount = 2, Submit = true, Items = new[] { new OrderItemInput { MenuItemId = 20, Quantity = 1 } },
        }, PosJson.Options),
        Lines = new[] { DraftLine(20, "Butter Naan") },
    };

    [Fact]
    public async Task PendingDraft_ShowsWaitingForConfirmation_AndCanBeChecked()
    {
        var key = Guid.NewGuid();
        var handler = HoldHandler(() => false);
        AddPageServices(await WaiterAsync(), handler);
        await SeedDraftAsync(WaitingDraft(key));

        var page = await RenderBuilderAsyncOnTable5();

        page.Find("[data-testid=draft-waiting]").TextContent.Should().Contain("Waiting for confirmation");
        page.FindAll(".banner.info").Should().BeEmpty("it is not simply unsent");

        await page.InvokeAsync(() => page.Find("[data-testid=check-status]").Click());

        handler.Calls.Should().Contain($"GET /api/orders/by-key/{key}");
        page.FindAll("[data-testid=draft-waiting]").Should().BeEmpty("the server never saw it, so it is an ordinary unsent draft again");
        (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5)))!.PendingKey.Should().BeNull();
        await StopRealtimeAsync();
    }

    // ---- the draft list on My orders ------------------------------------------------------------------------------

    private RouteHandler MyOrdersHandler(Func<HttpRequestMessage, object?>? extra = null) => new()
    {
        Respond = r => extra?.Invoke(r) ?? r.RequestUri!.AbsolutePath switch
        {
            "/api/orders/active" => new List<OrderSummaryDto>(),
            "/api/orders" => new PagedResult<OrderSummaryDto> { Items = Array.Empty<OrderSummaryDto>(), Page = 1, PageSize = 200, TotalCount = 0 },
            _ => null,
        },
    };

    private async Task<IRenderedComponent<MyOrdersPage>> RenderMyOrdersAsync(RouteHandler handler)
    {
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderComponent<MyOrdersPage>();
        await Task.Delay(300);
        return page;
    }

    [Fact]
    public async Task DraftList_ShowsUnsent_WaitingForConfirmation_AndFailedWithItsMessage()
    {
        var handler = MyOrdersHandler();
        AddPageServices(await WaiterAsync(), handler);
        await SeedDraftAsync(new WebDraft { Key = DraftKey.DineInNew(Me, 1), TableId = 1, TableCode = "T01", Lines = new[] { DraftLine(20, "Butter Naan") } });
        await SeedDraftAsync(new WebDraft { Key = DraftKey.DineInNew(Me, 2), TableId = 2, TableCode = "T02", PendingKey = Guid.NewGuid(), PendingRequest = "{}", Lines = new[] { DraftLine(20, "Butter Naan") } });
        await SeedDraftAsync(new WebDraft { Key = DraftKey.Takeaway(Me, Guid.NewGuid()), OrderType = OrderType.Takeaway, LastError = "Butter Naan is sold out.", Lines = new[] { DraftLine(20, "Butter Naan") } });

        var page = RenderComponent<HotelPOS.Client.Pages.Waiter.MyOrdersPage>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().HaveCount(3));

        var rows = page.FindAll("[data-testid=draft-row]").ToDictionary(r => r.GetAttribute("data-state")!);
        rows["Unsent"].QuerySelector("[data-testid=draft-state]")!.TextContent.Should().Be("Unsent draft");
        rows["WaitingForConfirmation"].QuerySelector("[data-testid=draft-state]")!.TextContent.Should().Be("Waiting for confirmation");
        rows["WaitingForConfirmation"].QuerySelector("[data-testid=draft-retry]").Should().NotBeNull();
        rows["WaitingForConfirmation"].QuerySelector("[data-testid=draft-check]").Should().NotBeNull();
        rows["WaitingForConfirmation"].QuerySelector("[data-testid=draft-discard]").Should().BeNull("a send that may be in the kitchen is not thrown away from here");
        rows["Failed"].QuerySelector("[data-testid=draft-state]")!.TextContent.Should().Be("Failed");
        rows["Failed"].QuerySelector("[data-testid=draft-message]")!.TextContent.Should().Be("Butter Naan is sold out.");
        rows["Unsent"].QuerySelector("[data-testid=draft-retry]").Should().BeNull();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task DraftList_Retry_ResendsTheStoredRequest_WithTheSameKeyAndBody()
    {
        var key = Guid.NewGuid();
        var handler = MyOrdersHandler(r => r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/orders"
            ? new OrderDetailDto { Id = 1, OrderNumber = 1005, TableId = 5, Status = OrderStatus.Submitted }
            : null);
        AddPageServices(await WaiterAsync(), handler);
        var draft = WaitingDraft(key);
        await SeedDraftAsync(draft);
        var page = RenderComponent<MyOrdersPage>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().HaveCount(1));

        await page.InvokeAsync(() => page.Find("[data-testid=draft-retry]").Click());

        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().BeEmpty("the server confirmed it"));
        var index = handler.Calls.FindIndex(c => c == "POST /api/orders");
        handler.Keys[index].Should().Be(key.ToString());
        handler.Bodies[index].Should().Be(draft.PendingRequest, "the very same body, not one rebuilt from the screen");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task DraftList_Retry_ADefiniteRefusal_BecomesFailed_AndKeepsTheItems()
    {
        var key = Guid.NewGuid();
        var handler = MyOrdersHandler();
        handler.Raw = r => r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/orders" ? Refusal(ErrorCodes.BusinessRule, "Butter Naan is sold out.") : null;
        AddPageServices(await WaiterAsync(), handler);
        await SeedDraftAsync(WaitingDraft(key));
        var page = RenderComponent<MyOrdersPage>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().HaveCount(1));

        await page.InvokeAsync(() => page.Find("[data-testid=draft-retry]").Click());

        page.WaitForAssertion(() => page.Find("[data-testid=draft-row]").GetAttribute("data-state").Should().Be("Failed"));
        page.Find("[data-testid=draft-message]").TextContent.Should().Be("Butter Naan is sold out.");
        var stored = (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5)))!;
        (stored.PendingKey, stored.PendingRequest).Should().Be((null, null));
        stored.Lines.Should().ContainSingle();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task DraftList_CheckStatus_WhenTheServerHasIt_ClearsTheDraft_AndWhenItHasNot_MakesItUnsent()
    {
        var found = Guid.NewGuid();
        var handler = MyOrdersHandler(r => r.RequestUri!.AbsolutePath == $"/api/orders/by-key/{found}"
            ? new OrderDetailDto { Id = 4, OrderNumber = 1004, TableId = 1, Status = OrderStatus.Submitted }
            : null);
        AddPageServices(await WaiterAsync(), handler);
        await SeedDraftAsync(WaitingDraft(Guid.NewGuid()) with { Key = DraftKey.DineInNew(Me, 5) });
        await SeedDraftAsync(WaitingDraft(found) with { Key = DraftKey.DineInNew(Me, 1), TableId = 1, TableCode = "T01" });
        var page = RenderComponent<MyOrdersPage>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().HaveCount(2));

        await page.InvokeAsync(() => page.FindAll("[data-testid=draft-row]").Single(r => r.TextContent.Contains("T01")).QuerySelector("[data-testid=draft-check]")!.Click());
        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().HaveCount(1, "the server has the order: nothing left to send"));

        await page.InvokeAsync(() => page.Find("[data-testid=draft-check]").Click());
        page.WaitForAssertion(() => page.Find("[data-testid=draft-row]").GetAttribute("data-state").Should().Be("Unsent"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task DraftList_Resume_OpensTheDraftWhereItBelongs_AndDiscardRemovesAnUnsentOne()
    {
        AddPageServices(await WaiterAsync(), MyOrdersHandler());
        var id = Guid.NewGuid();
        await SeedDraftAsync(new WebDraft { Key = DraftKey.Takeaway(Me, id), OrderType = OrderType.Takeaway, Lines = new[] { DraftLine(20, "Butter Naan") } });
        var page = RenderComponent<MyOrdersPage>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().HaveCount(1));

        await page.InvokeAsync(() => page.Find("[data-testid=draft-resume]").Click());

        Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith($"orders/new?type=takeaway&draft={id}");

        await page.InvokeAsync(() => page.Find("[data-testid=draft-discard]").Click());
        page.WaitForAssertion(() => page.FindAll("[data-testid=draft-row]").Should().BeEmpty());
        (await Services.GetRequiredService<DraftStore>().ListAsync(Me)).Should().BeEmpty();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ADefiniteRefusalOnSend_KeepsTheCart_AndTheListShowsWhyItFailed()
    {
        var handler = HoldHandler(() => false);
        handler.Raw = r => r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/orders" ? Refusal(ErrorCodes.BusinessRule, "Butter Naan is sold out.") : null;
        var page = await RenderBuilderAsync(handler);
        await AddButterNaanAsync(page);

        await SendFromReviewAsync(page);

        var stored = (await Services.GetRequiredService<DraftStore>().LoadAsync(DraftKey.DineInNew(Me, 5)))!;
        stored.LastError.Should().Be("Butter Naan is sold out.");
        stored.State.Should().Be(DraftState.Failed);
        stored.Lines.Should().ContainSingle();
        (await Services.GetRequiredService<DraftStore>().ListAsync(Me)).Single().Message.Should().Be("Butter Naan is sold out.");
        await StopRealtimeAsync();
    }
}
