using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Phase 6 Task 5 (DRF-003, ORD-003): a held (server draft) order is edited with ReplaceItems and sent with Submit, never Append.</summary>
public sealed partial class WaiterScreensTests
{
    private static OrderDetailDto HeldOrder(string rowVersion = "RV1", params OrderItemDto[] items) => new()
    {
        Id = 1, OrderNumber = 1005, TableId = 5, TableCode = "T05", WaiterId = Me, WaiterName = "Arun", GuestCount = 2, Status = OrderStatus.Draft, CanModify = true,
        RowVersion = rowVersion, Items = items,
    };

    private static OrderItemDto HeldNaan(int quantity) =>
        new() { Id = 31, MenuItemId = 20, ItemName = "Butter Naan", Quantity = quantity, UnitPrice = 50m, LineTotal = 50m * quantity, Status = OrderItemStatus.Draft };

    private RouteHandler HeldHandler(OrderDetailDto held, Func<HttpRequestMessage, HttpResponseMessage?>? raw = null) => new()
    {
        Raw = raw,
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => Menu,
            ("GET", "/api/tables/5") => Table5(TableStatus.Occupied, 1),
            ("GET", "/api/orders/1") => held,
            ("PUT", "/api/orders/1/items") => held with { RowVersion = "RV2" },
            ("POST", "/api/orders/1/submit") => held with { Status = OrderStatus.Submitted, RowVersion = "RV3" },
            _ => null,
        },
    };

    [Fact]
    public async Task ResumeHeldOrder_SendsViaSubmit_NeverAppend()
    {
        var handler = HeldHandler(HeldOrder("RV1", HeldNaan(2)));
        var page = await RenderBuilderAsync(handler, orderId: 1);

        await OpenReviewAsync(page);
        page.Find("[data-testid=send]").TextContent.Should().Contain("Send to kitchen");
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        var replace = handler.Calls.FindIndex(c => c == "PUT /api/orders/1/items");
        var submit = handler.Calls.FindIndex(c => c == "POST /api/orders/1/submit");
        replace.Should().BeGreaterThanOrEqualTo(0);
        submit.Should().BeGreaterThan(replace, "the items are saved first, then the order is sent");
        var body = JsonSerializer.Deserialize<ReplaceOrderItemsRequest>(handler.Bodies[replace], PosJson.Options)!;
        body.RowVersion.Should().Be("RV1");
        body.Items.Should().ContainSingle().Which.Should().Match<OrderItemInput>(i => i.MenuItemId == 20 && i.Quantity == 2);
        handler.Calls.Should().NotContain("POST /api/orders/1/items", "the server refuses an append to a draft");
        _storage.Items.Keys.Should().NotContain(k => k.StartsWith("hotelpos.draft", StringComparison.Ordinal));
        page.WaitForAssertion(() => Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri.Should().EndWith("tables/5"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LockChairsThenSend_SubmitsTheDraft()
    {
        // Locking chairs makes an empty server draft and opens the builder on it; the items are added there.
        var handler = HeldHandler(HeldOrder("RV1"));
        var page = await RenderBuilderAsync(handler, orderId: 1);
        await AddButterNaanAsync(page);

        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        var replace = handler.Calls.FindIndex(c => c == "PUT /api/orders/1/items");
        JsonSerializer.Deserialize<ReplaceOrderItemsRequest>(handler.Bodies[replace], PosJson.Options)!.Items.Single().MenuItemId.Should().Be(20);
        handler.Calls.Should().Contain("POST /api/orders/1/submit").And.NotContain("POST /api/orders/1/items");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task HeldOrder_SaveDraft_KeepsItHeld_WithoutSubmitting()
    {
        var handler = HeldHandler(HeldOrder("RV1", HeldNaan(1)));
        var page = await RenderBuilderAsync(handler, orderId: 1);
        await AddButterNaanAsync(page);

        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=save-draft]").Click());

        handler.Calls.Should().Contain("PUT /api/orders/1/items").And.NotContain("POST /api/orders/1/submit").And.NotContain("POST /api/orders/1/items");
        Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri.Should().EndWith("my-orders");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task HeldOrder_ASubmitWhoseReplyWasLost_IsRetriedWithoutReplacingTheItemsAgain()
    {
        var submits = 0;
        var handler = HeldHandler(HeldOrder("RV1", HeldNaan(1)), r =>
            r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/orders/1/submit" && ++submits <= 2 ? throw new HttpRequestException("offline") : null);
        var page = await RenderBuilderAsync(handler, orderId: 1);
        await OpenReviewAsync(page);

        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        handler.Calls.Count(c => c == "PUT /api/orders/1/items").Should().Be(1, "a second Replace with the old row version would be refused as a conflict");
        handler.Calls.Count(c => c == "POST /api/orders/1/submit").Should().BeGreaterThanOrEqualTo(2);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task HeldOrder_SentFromAnotherDevice_IsNotSentAgainWithTheWholeCart()
    {
        // The held order was submitted elsewhere while this phone still had it: Submit finds it no longer a draft, so nothing is duplicated.
        var submitSeen = false;
        var handler = HeldHandler(HeldOrder("RV1", HeldNaan(1)), r =>
            r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/orders/1/submit" && (submitSeen = true)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                {
                    Content = new StringContent("{\"success\":false,\"message\":\"The order is no longer a draft.\",\"errors\":[{\"code\":\"INVALID_STATE_TRANSITION\",\"message\":\"The order is no longer a draft.\"}]}", System.Text.Encoding.UTF8, "application/json"),
                }
                : null);
        var original = handler.Respond;
        handler.Respond = r => r.Method.Method == "GET" && r.RequestUri!.AbsolutePath == "/api/orders/1" && submitSeen
            ? HeldOrder("RV3", HeldNaan(1)) with { Status = OrderStatus.Submitted }
            : original(r);
        var page = await RenderBuilderAsync(handler, orderId: 1);
        await OpenReviewAsync(page);

        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        handler.Calls.Should().NotContain("POST /api/orders/1/items");
        Services.GetRequiredService<ToastService>().Items.Should().Contain(t => t.Text.Contains("sent to the kitchen"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task MyOrders_HeldOrder_ResumeOpensTheBuilderOnThatOrder_NotTheTablePage()
    {
        var handler = new RouteHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/api/orders/active" => new List<OrderSummaryDto>(),
                "/api/orders" => r.RequestUri!.Query.Contains("status=Draft")
                    ? new PagedResult<OrderSummaryDto>
                    {
                        Items = new[]
                        {
                            Summary(8, "T08", Me, OrderStatus.Draft, 15),
                            Summary(9, "T09", Me, OrderStatus.Draft, 9) with { TableId = null, TableCode = null, OrderType = OrderType.Takeaway },
                        },
                        Page = 1, PageSize = 200, TotalCount = 2,
                    }
                    : new PagedResult<OrderSummaryDto> { Items = Array.Empty<OrderSummaryDto>(), Page = 1, PageSize = 200, TotalCount = 0 },
                _ => null,
            },
        };
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderComponent<MyOrdersPage>();
        page.WaitForAssertion(() => page.FindAll(".tabs .tab").Select(t => t.TextContent.Replace(" ", string.Empty)).Should().Equal("Active0", "Held2", "Completed"));
        await page.InvokeAsync(() => page.FindAll(".tabs .tab").Single(t => t.TextContent.Contains("Held")).Click());
        page.WaitForAssertion(() => page.FindAll("[data-testid=held-order-card]").Should().HaveCount(2));
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();

        Task Resume(string orderNumber) => page.InvokeAsync(() => page.FindAll("[data-testid=held-order-card]")
            .Single(c => c.TextContent.Contains(orderNumber)).QuerySelector("[data-testid=resume-order]")!.Click());

        await Resume("#1008");
        nav.Uri.Should().EndWith("tables/8/order/8/add");

        await Resume("#1009");
        nav.Uri.Should().EndWith("orders/9/add", "a held takeaway has no table");
        await StopRealtimeAsync();
    }
}
