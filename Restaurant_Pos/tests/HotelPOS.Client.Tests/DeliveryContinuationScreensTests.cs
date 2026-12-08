using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Owner UAT 2026-12-08, UAT-03: a waiter sent a delivery (customer, phone, address), opened it again from My orders and added food; the
/// phone asked for the delivery details again. Continuing a delivery now shows its customer once and never asks again.
/// </summary>
public sealed partial class WaiterScreensTests
{
    private static OrderDetailDto SentDelivery(OrderStatus status = OrderStatus.Preparing) => Detail(status, true) with
    {
        TableId = null, TableCode = null, OrderType = OrderType.Delivery, GuestCount = 1,
        CustomerName = "Priya", CustomerPhone = "9876543210", DeliveryAddress = "12 Gandhi Road", DeliveryNotes = "Gate 2",
    };

    private RouteHandler DeliveryHandler(OrderDetailDto order) => new()
    {
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => Menu,
            ("GET", "/api/orders/1") => order,
            ("POST", "/api/orders/1/items") => order,
            ("PUT", "/api/orders/1/delivery-details") => order with { CustomerName = "Priya S", RowVersion = "RV2" },
            _ => null,
        },
    };

    // My orders opens a delivery as orders/{id}/add: no table on the route.
    private async Task<IRenderedComponent<OrderBuilderPage>> RenderDeliveryContinuationAsync(RouteHandler handler)
    {
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderComponent<OrderBuilderPage>(p => p.Add(x => x.OrderId, 1));
        page.WaitForAssertion(() => page.FindAll("button.item-card").Should().NotBeEmpty());
        await Task.Delay(500);
        return page;
    }

    [Fact]
    public async Task UAT03_AddingFoodToASentDelivery_DoesNotAskForTheCustomerAgain()
    {
        var handler = DeliveryHandler(SentDelivery());
        var page = await RenderDeliveryContinuationAsync(handler);

        page.WaitForAssertion(() => page.Find("[data-testid=delivery-summary-text]").TextContent.Should().Contain("Priya").And.Contain("9876543210").And.Contain("12 Gandhi Road"));
        page.FindAll("[data-testid=delivery-name]").Should().BeEmpty("the delivery sheet is not opened for an order that exists");

        await AddButterNaanAsync(page);
        await OpenReviewAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/items"));
        handler.Calls.Should().NotContain(c => c.StartsWith("POST /api/orders", StringComparison.Ordinal) && c != "POST /api/orders/1/items",
            "the items are added to the same delivery, never a new order");
        page.FindAll("[data-testid=delivery-name]").Should().BeEmpty();
        var body = JsonSerializer.Deserialize<AppendOrderItemsRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/orders/1/items")], PosJson.Options)!;
        body.Items.Should().ContainSingle();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task UAT03_EditDetails_ChangesTheCustomerOnTheServer()
    {
        var handler = DeliveryHandler(SentDelivery());
        var page = await RenderDeliveryContinuationAsync(handler);

        await page.InvokeAsync(() => page.Find("[data-testid=edit-delivery-details]").Click());
        page.Find("[data-testid=delivery-name]").GetAttribute("value").Should().Be("Priya", "the sheet opens with the order's customer");
        page.Find("[data-testid=delivery-name]").Change("Priya S");
        await page.InvokeAsync(() => page.Find("[data-testid=save-delivery-details]").Click());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("PUT /api/orders/1/delivery-details"));
        var body = JsonSerializer.Deserialize<UpdateDeliveryDetailsRequest>(handler.Bodies[handler.Calls.IndexOf("PUT /api/orders/1/delivery-details")], PosJson.Options)!;
        (body.CustomerName, body.CustomerPhone, body.DeliveryAddress).Should().Be(("Priya S", "9876543210", "12 Gandhi Road"));
        page.WaitForAssertion(() => page.Find("[data-testid=delivery-summary-text]").TextContent.Should().Contain("Priya S"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task UAT03_ABilledDelivery_OffersNoEditDetails()
    {
        var page = await RenderDeliveryContinuationAsync(DeliveryHandler(SentDelivery(OrderStatus.Billed)));

        page.WaitForAssertion(() => page.Find("[data-testid=delivery-summary-text]").TextContent.Should().Contain("Priya"));
        page.FindAll("[data-testid=edit-delivery-details]").Should().BeEmpty("the bill already carries the customer");
        await StopRealtimeAsync();
    }
}
