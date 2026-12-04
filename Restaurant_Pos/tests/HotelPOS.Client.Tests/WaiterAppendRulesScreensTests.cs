using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Phase 6 merge step: the phone uses what the server says when items cannot be added (ORD-010, AO3, ORD-008): a lost race keeps the cart and
/// offers Review &amp; resend; a requested bill can be withdrawn; a paid order takes a supplemental order; a finalized invoice needs a manager.
/// </summary>
public sealed partial class WaiterScreensTests
{
    private static HttpResponseMessage AppendRefusal(string code, string reason, int currentItems = 2, string message = "Refused by the server.") => new(HttpStatusCode.Conflict)
    {
        Content = JsonContent.Create(new ApiResponse<AppendConflictDto>
        {
            Success = false,
            Message = message,
            Data = new AppendConflictDto { OrderRowVersion = "RV9", Reason = reason, CurrentItemsCount = currentItems },
            Errors = new[] { new ApiError(code, message) },
        }, options: PosJson.Options),
    };

    // The first append is refused with this response; later ones go through.
    private RouteHandler AppendRulesHandler(OrderDetailDto order, Func<HttpResponseMessage> firstAppend)
    {
        var appends = 0;
        return new RouteHandler
        {
            Raw = r => r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/orders/1/items" && ++appends == 1 ? firstAppend() : null,
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/menu") => Menu,
                ("GET", "/api/tables/5") => Table5(TableStatus.Preparing, 1),
                ("GET", "/api/orders/1") => order,
                ("POST", "/api/orders/1/items") => order,
                ("POST", "/api/orders/1/withdraw-bill") => order with { Status = OrderStatus.Served, RowVersion = "RV10" },
                ("POST", "/api/orders/1/supplemental") => order with { Id = 2, OrderNumber = 1006, ParentOrderId = 1, Status = OrderStatus.Submitted, SeatingLabel = "T05 · Bill A+" },
                _ => null,
            },
        };
    }

    private async Task<IRenderedComponent<OrderBuilderPage>> SendRefusedAppendAsync(RouteHandler handler)
    {
        var page = await RenderBuilderAsync(handler, orderId: 1);
        await AddButterNaanAsync(page);
        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());
        return page;
    }

    private static List<string> AppendKeys(RouteHandler handler, string call = "POST /api/orders/1/items") =>
        handler.Calls.Select((c, i) => (c, i)).Where(x => x.c == call).Select(x => handler.Keys[x.i]).ToList();

    [Fact]
    public async Task AppendConflict_KeepsTheCart_AndOffersReviewAndResend()
    {
        var handler = AppendRulesHandler(Detail(OrderStatus.Preparing, true), () => AppendRefusal(ErrorCodes.ConcurrencyConflict, AppendConflictReasons.Changed, currentItems: 3));
        var page = await SendRefusedAppendAsync(handler);

        page.WaitForAssertion(() => page.Find("[data-testid=append-refusal]").TextContent.Should().Contain("changed on another device").And.Contain("3 items"));
        page.FindAll("#cart-lines > *").Should().NotBeEmpty("the new items are kept");
        await page.InvokeAsync(() => page.Find("[data-testid=review-resend]").Click());
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        var keys = AppendKeys(handler);
        keys.Should().HaveCount(2);
        keys[1].Should().NotBe(keys[0], "the refused send spent its key; the resend is a new operation");
        page.WaitForAssertion(() => Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("tables/5"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task AppendWhileBillRequested_OffersWithdraw_WithAReason_ThenTheItemsGoThrough()
    {
        var handler = AppendRulesHandler(Detail(OrderStatus.BillRequested, false, KitchenOrderStatus.Completed, bill: true), () => AppendRefusal(ErrorCodes.WithdrawBillFirst, AppendConflictReasons.BillRequested));
        var page = await SendRefusedAppendAsync(handler);

        page.WaitForAssertion(() => page.Find("[data-testid=append-refusal]").TextContent.Should().Contain("bill"));
        page.FindAll("[data-testid=send-supplemental]").Should().BeEmpty();
        page.Find("[data-testid=withdraw-reason]").Change("Guest wants dessert");
        await page.InvokeAsync(() => page.Find("[data-testid=withdraw-bill]").Click());

        var withdraw = handler.Calls.FindIndex(c => c == "POST /api/orders/1/withdraw-bill");
        withdraw.Should().BeGreaterThanOrEqualTo(0);
        var body = JsonSerializer.Deserialize<WithdrawBillRequest>(handler.Bodies[withdraw], PosJson.Options)!;
        body.Reason.Should().Be("Guest wants dessert");
        body.RowVersion.Should().Be("RV9", "the version the refusal reported is the order as it is now");
        page.WaitForAssertion(() => page.FindAll("[data-testid=append-refusal]").Should().BeEmpty());

        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());
        AppendKeys(handler).Should().HaveCount(2);
        page.WaitForAssertion(() => Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("tables/5"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task AppendWhileBillRequested_ByAnotherWaitersOrder_DoesNotOfferWithdraw()
    {
        var handler = AppendRulesHandler(Detail(OrderStatus.BillRequested, false, KitchenOrderStatus.Completed, bill: true) with { WaiterId = Me + 1 },
            () => AppendRefusal(ErrorCodes.WithdrawBillFirst, AppendConflictReasons.BillRequested));
        var page = await SendRefusedAppendAsync(handler);

        page.WaitForAssertion(() => page.Find("[data-testid=append-refusal]").TextContent.Should().Contain("bill"));
        page.FindAll("[data-testid=withdraw-bill]").Should().BeEmpty("only the order's waiter or the counter may withdraw the bill request");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task AppendRefused_InvoiceFinalized_SaysAManagerMustReopen_AndOffersNothingElse()
    {
        var handler = AppendRulesHandler(Detail(OrderStatus.Billed, false, KitchenOrderStatus.Completed, bill: true), () => AppendRefusal(ErrorCodes.InvoiceFinalized, AppendConflictReasons.InvoiceFinalized));
        var page = await SendRefusedAppendAsync(handler);

        page.WaitForAssertion(() => page.Find("[data-testid=append-refusal]").TextContent.Should().Contain("manager"));
        page.FindAll("[data-testid=withdraw-bill]").Should().BeEmpty();
        page.FindAll("[data-testid=send-supplemental]").Should().BeEmpty();
        page.FindAll("[data-testid=review-resend]").Should().BeEmpty();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task AppendRefused_OrderPaid_SendsTheItemsAsASupplementalOrder_WithAKey()
    {
        // The order looked open when the builder opened; it was paid at the counter before the items were sent.
        var handler = AppendRulesHandler(Detail(OrderStatus.Served, true, KitchenOrderStatus.Completed), () => AppendRefusal(ErrorCodes.OrderPaid, AppendConflictReasons.Paid));
        var page = await SendRefusedAppendAsync(handler);

        page.WaitForAssertion(() => page.Find("[data-testid=append-refusal]").TextContent.Should().Contain("paid"));
        await page.InvokeAsync(() => page.Find("[data-testid=send-supplemental]").Click());

        var supplemental = handler.Calls.FindIndex(c => c == "POST /api/orders/1/supplemental");
        supplemental.Should().BeGreaterThanOrEqualTo(0);
        handler.Keys[supplemental].Should().NotBeEmpty("the server requires a key on a supplemental order");
        JsonSerializer.Deserialize<AppendOrderItemsRequest>(handler.Bodies[supplemental], PosJson.Options)!.Items
            .Should().ContainSingle().Which.MenuItemId.Should().Be(20);
        AppendKeys(handler).Should().ContainSingle("the paid order itself is never appended to again");
        page.WaitForAssertion(() => Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("tables/5"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task HeldOrder_Submit_CarriesAnIdempotencyKey()
    {
        var handler = HeldHandler(HeldOrder("RV1", HeldNaan(2)));
        var page = await RenderBuilderAsync(handler, orderId: 1);

        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        AppendKeys(handler, "POST /api/orders/1/submit").Should().ContainSingle().Which.Should().NotBeEmpty("a lost answer to Submit can be retried and replayed (ORD-009)");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_WithdrawBill_AsksForAReason_AndPostsItWithTheOrderVersion()
    {
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => Table5(TableStatus.Billing, 1),
                ("GET", "/api/orders/1") => Detail(OrderStatus.BillRequested, false, KitchenOrderStatus.Completed, bill: true),
                ("POST", "/api/orders/1/withdraw-bill") => Detail(OrderStatus.Served, true, KitchenOrderStatus.Completed),
                _ => null,
            },
        };
        var page = await RenderDetailsAsync(handler);

        await page.InvokeAsync(() => page.Find("[data-action=withdraw-bill]").Click());
        page.Find("[data-testid=withdraw-reason]").Change("Guest wants dessert");
        await page.InvokeAsync(() => page.Find("[data-testid=confirm-withdraw]").Click());

        var withdraw = handler.Calls.FindIndex(c => c == "POST /api/orders/1/withdraw-bill");
        withdraw.Should().BeGreaterThanOrEqualTo(0);
        var body = JsonSerializer.Deserialize<WithdrawBillRequest>(handler.Bodies[withdraw], PosJson.Options)!;
        body.Should().Be(new WithdrawBillRequest { Reason = "Guest wants dessert", RowVersion = "RV1" });
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Builder_OnAPaidOrder_SendsTheItemsAsASupplementalOrder_NotAnAppend()
    {
        var handler = AppendRulesHandler(Detail(OrderStatus.Paid, false, KitchenOrderStatus.Completed, bill: true) with { BillLetter = "A" }, () => AppendRefusal(ErrorCodes.OrderPaid, AppendConflictReasons.Paid));
        var page = await RenderBuilderAsync(handler, orderId: 1);
        await AddButterNaanAsync(page);
        await OpenReviewAsync(page);

        page.Find("[data-testid=send]").TextContent.Should().Contain("Bill A+");
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        handler.Calls.Should().Contain("POST /api/orders/1/supplemental").And.NotContain("POST /api/orders/1/items");
        await StopRealtimeAsync();
    }
}
