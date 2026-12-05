using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Api.Tests;

// FPG-KITCHEN (owner decision BD-04b) over HTTP: payment never confirms physical food collection. A paid order's Ready food stays on the
// kitchen board until the waiter confirms pickup (dine-in) or the counter hands it over (takeaway); the order is Completed only then.
public class KitchenSettlementApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public KitchenSettlementApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string url, object? body = null, Guid? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: PosJson.Options);
        }

        if (key is { } k)
        {
            request.Headers.Add(PosHeaders.IdempotencyKey, k.ToString());
        }

        return client.SendAsync(request);
    }

    private async Task<TableDto> NewTableAsync(string code)
    {
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var sections = await (await manager.GetAsync("/api/sections")).ReadEnvelopeAsync<List<SectionDto>>();
        (await manager.PostAsJsonAsync("/api/tables", new CreateTableRequest { Code = code, SectionId = sections.Data!.First(s => s.IsActive).Id, Capacity = 4 }, PosJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var map = await (await manager.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>();
        return map.Data!.Sections.SelectMany(s => s.Tables).Single(t => t.Code == code);
    }

    // A Ready order, its bill requested and PAID in cash at a billing terminal. Returns the ticket id.
    private async Task<(OrderDetailDto Order, int TicketId)> PaidReadyOrderAsync(OrderType type, string? tableCode)
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var naan = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!.Items.First(i => i.Name == "Butter Naan");
        var table = tableCode is null ? null : await NewTableAsync(tableCode);
        var created = await (await Post(waiter, "/api/orders", new CreateOrderRequest
        {
            OrderType = type,
            TableId = table?.Id,
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid())).ReadEnvelopeAsync<OrderDetailDto>();
        created.Success.Should().BeTrue(created.Message);
        var order = created.Data!;
        var ticketId = order.Tickets.Single().Id;

        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        (await Post(kitchen, $"/api/kitchen/orders/{ticketId}/start")).EnsureSuccessStatusCode();
        (await Post(kitchen, $"/api/kitchen/orders/{ticketId}/ready")).EnsureSuccessStatusCode();

        var bill = (await (await Post(waiter, $"/api/orders/{order.Id}/request-bill", null, Guid.NewGuid())).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var counter = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILLING-FK");
        var paid = await Post(counter, $"/api/billing/{bill.Id}/payments", new AddPaymentRequest
        {
            PaymentMethodId = 1, Amount = bill.GrandTotal, Tendered = bill.GrandTotal, RowVersion = bill.RowVersion,
        }, Guid.NewGuid());
        paid.StatusCode.Should().Be(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        return (order, ticketId);
    }

    private async Task<OrderDetailDto> OrderAsync(int id)
    {
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        return (await (await manager.GetAsync($"/api/orders/{id}")).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
    }

    [Fact]
    public async Task DineIn_PaidReadyFood_StaysOnTheKitchenBoard_UntilTheWaiterConfirmsPickup()
    {
        var (order, ticketId) = await PaidReadyOrderAsync(OrderType.DineIn, "FK1");

        (await OrderAsync(order.Id)).Status.Should().Be(OrderStatus.Paid, "payment does not carry the food to the table");
        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var board = (await (await kitchen.GetAsync("/api/kitchen/orders")).ReadEnvelopeAsync<KitchenTicketListDto>()).Data!;
        board.Tickets.Should().ContainSingle(t => t.Id == ticketId && t.Status == KitchenOrderStatus.Ready);

        // The cashier who took the money cannot confirm pickup; the order's waiter can.
        var counter = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILLING-FK");
        (await Post(counter, $"/api/kitchen/orders/{ticketId}/complete")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var home = (await (await waiter.GetAsync("/api/waiter/home")).ReadEnvelopeAsync<WaiterHomeDto>()).Data!;
        home.ReadyTickets.Should().Contain(t => t.Id == ticketId, "the waiter's pickup list still shows a paid order's food");
        var caps = (await (await waiter.GetAsync($"/api/orders/{order.Id}/capabilities")).ReadEnvelopeAsync<HotelPOS.Contracts.Security.CapabilitiesDto>()).Data!;
        caps.Has(HotelPOS.Contracts.Security.OrderActions.Serve).Should().BeTrue();

        var picked = await (await Post(waiter, $"/api/kitchen/orders/{ticketId}/complete")).ReadEnvelopeAsync<KitchenTicketDto>();

        picked.Success.Should().BeTrue(picked.Message);
        (picked.Data!.Status, picked.Data.PickupKind).Should().Be((KitchenOrderStatus.Completed, PickupKind.WaiterPickup));
        (await OrderAsync(order.Id)).Status.Should().Be(OrderStatus.Completed);
    }

    [Fact]
    public async Task Takeaway_PaidReadyFood_WaitsForTheCounterHandover_ThenTheOrderCompletes()
    {
        var (order, ticketId) = await PaidReadyOrderAsync(OrderType.Takeaway, null);

        (await OrderAsync(order.Id)).Status.Should().Be(OrderStatus.Paid);
        var counter = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILLING-FK");
        var workspace = (await (await counter.GetAsync("/api/cashier/workspace")).ReadEnvelopeAsync<CashierWorkspaceDto>()).Data!;
        workspace.CounterTickets.Should().Contain(t => t.TicketId == ticketId, "a paid takeaway still waits at the counter");

        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        (await Post(kitchen, $"/api/kitchen/orders/{ticketId}/handover", new HandoverRequest())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var handed = await (await Post(counter, $"/api/kitchen/orders/{ticketId}/handover", new HandoverRequest { CollectedBy = "Ravi" })).ReadEnvelopeAsync<KitchenTicketDto>();

        handed.Success.Should().BeTrue(handed.Message);
        (handed.Data!.Status, handed.Data.PickupKind).Should().Be((KitchenOrderStatus.Completed, PickupKind.CounterHandover));
        (await OrderAsync(order.Id)).Status.Should().Be(OrderStatus.Completed);
    }

    // The kitchen screen's one-tap "Served": the cook gives the Ready food out and clears the ticket, dine-in or takeaway. It needs
    // kitchen.operate, so the read-only Admin board and the cashier cannot use it.
    [Theory]
    [InlineData(OrderType.Takeaway, null)]
    [InlineData(OrderType.DineIn, "FK3")]
    public async Task TheKitchen_CanMarkReadyFoodServed_ButAdminAndCashierCannot(OrderType type, string? tableCode)
    {
        var (order, ticketId) = await PaidReadyOrderAsync(type, tableCode);

        var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        (await Post(admin, $"/api/kitchen/orders/{ticketId}/serve")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "the Admin kitchen board is read-only");
        var counter = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILLING-FK");
        (await Post(counter, $"/api/kitchen/orders/{ticketId}/serve")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var served = await (await Post(kitchen, $"/api/kitchen/orders/{ticketId}/serve")).ReadEnvelopeAsync<KitchenTicketDto>();

        served.Success.Should().BeTrue(served.Message);
        (served.Data!.Status, served.Data.PickupKind).Should().Be((KitchenOrderStatus.Completed, PickupKind.KitchenServed));
        (await OrderAsync(order.Id)).Status.Should().Be(OrderStatus.Completed, "the order was paid and its food is out");
        var again = await (await Post(kitchen, $"/api/kitchen/orders/{ticketId}/serve")).ReadEnvelopeAsync<KitchenTicketDto>();
        again.Success.Should().BeTrue("a second tap (or a retry) is harmless");
    }
}
