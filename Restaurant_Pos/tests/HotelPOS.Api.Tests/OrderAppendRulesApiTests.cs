using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Common;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Api.Tests;

// Phase 6 (ORD-008/009/010, SEC-004, AO3): submit is idempotent, append conflicts are described, and the append rules per order state.
// Own tables per test, nothing depends on the demo data.
public class OrderAppendRulesApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public OrderAppendRulesApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<TableDto> NewTableAsync(string code, int capacity = 4)
    {
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var sections = await (await manager.GetAsync("/api/sections")).ReadEnvelopeAsync<List<SectionDto>>();
        (await manager.PostAsJsonAsync("/api/tables", new CreateTableRequest { Code = code, SectionId = sections.Data!.First(s => s.IsActive).Id, Capacity = capacity }, PosJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        var map = await (await manager.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>();
        return map.Data!.Sections.SelectMany(s => s.Tables).Single(t => t.Code == code);
    }

    private static async Task<MenuEntryDto> NaanAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!.Items.First(i => i.Name == "Butter Naan");

    private static Task<HttpResponseMessage> Post(HttpClient client, string url, object? body, Guid? key)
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

    private static async Task<OrderDetailDto> DraftAsync(HttpClient client, TableDto table, MenuEntryDto naan)
    {
        var response = await Post(client, "/api/orders", new CreateOrderRequest
        {
            TableId = table.Id,
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = false,
        }, Guid.NewGuid());
        var envelope = await response.ReadEnvelopeAsync<OrderDetailDto>();
        envelope.Success.Should().BeTrue(envelope.Message);
        return envelope.Data!;
    }

    // ORD-009: a retried submit (the answer was lost) is answered with the stored success, not with "already sent".
    [Fact]
    public async Task Submit_RetriedWithSameKey_ReplaysSuccess()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var table = await NewTableAsync("OA1");
        var draft = await DraftAsync(waiter, table, await NaanAsync(waiter));
        var key = Guid.NewGuid();

        var first = await Post(waiter, $"/api/orders/{draft.Id}/submit", null, key);
        var retry = await Post(waiter, $"/api/orders/{draft.Id}/submit", null, key);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        retry.StatusCode.Should().Be(HttpStatusCode.OK, "the first answer is replayed, not refused as 'already sent'");
        retry.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).Should().Equal("true");
        (await retry.ReadEnvelopeAsync<OrderDetailDto>()).Data!.Status.Should().NotBe(OrderStatus.Draft);
    }

    // Older clients send no key on submit: it must keep working (the Draft guard already makes a repeat harmless).
    [Fact]
    public async Task Submit_WithoutAKey_StillWorks()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var table = await NewTableAsync("OA2");
        var draft = await DraftAsync(waiter, table, await NaanAsync(waiter));

        var response = await Post(waiter, $"/api/orders/{draft.Id}/submit", null, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.ReadEnvelopeAsync<OrderDetailDto>()).Data!.Status.Should().NotBe(OrderStatus.Draft);
    }
    // The kitchen cooks the order and the waiter serves it, so the bill can be requested.
    private async Task<OrderDetailDto> ServedOrderAsync(TableDto table, MenuEntryDto naan)
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var response = await Post(waiter, "/api/orders", new CreateOrderRequest
        {
            TableId = table.Id,
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        var order = (await response.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        foreach (var ticket in order.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        }

        return (await (await waiter.PostAsync($"/api/orders/{order.Id}/serve", null)).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
    }

    // AO3 over HTTP: the refusal names the way out, the way out works, and the very same request (same key) then goes through,
    // because "the bill was requested" describes that moment and is not stored for replay.
    [Fact]
    public async Task AppendWhileBillRequested_Is409WithdrawBillFirst_AndAfterTheWithdrawTheSameKeyAppends()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var table = await NewTableAsync("OA3");
        var naan = await NaanAsync(waiter);
        var order = await ServedOrderAsync(table, naan);
        (await Post(waiter, $"/api/orders/{order.Id}/request-bill", null, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.OK);
        var append = new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } } };
        var key = Guid.NewGuid();

        var refused = await Post(waiter, $"/api/orders/{order.Id}/items", append, key);
        var envelope = await refused.ReadEnvelopeAsync<AppendConflictDto>();

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        envelope.Errors.Single().Code.Should().Be(ErrorCodes.WithdrawBillFirst);
        envelope.Data!.Reason.Should().Be(AppendConflictReasons.BillRequested);
        envelope.Data.CurrentItemsCount.Should().Be(1);

        var current = (await (await waiter.GetAsync($"/api/orders/{order.Id}")).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        var withdrawn = await Post(waiter, $"/api/orders/{order.Id}/withdraw-bill", new WithdrawBillRequest { Reason = "Guests want one more naan", RowVersion = current.RowVersion }, Guid.NewGuid());
        withdrawn.StatusCode.Should().Be(HttpStatusCode.OK);
        (await withdrawn.ReadEnvelopeAsync<OrderDetailDto>()).Data!.Status.Should().Be(OrderStatus.Served);

        var retry = await Post(waiter, $"/api/orders/{order.Id}/items", append, key);

        retry.StatusCode.Should().Be(HttpStatusCode.OK, "the stored refusal must not be replayed once the bill request is gone");
        retry.Headers.Contains(IdempotencyMiddleware.ReplayedHeader).Should().BeFalse();
        (await retry.ReadEnvelopeAsync<OrderDetailDto>()).Data!.Items.Select(i => i.BatchNumber).Should().Equal(1, 2);
    }

    [Fact]
    public async Task Supplemental_NeedsAKey_AndAnUnknownOrderIs404_AndAnOpenOrderIsRefused()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var table = await NewTableAsync("OA4");
        var naan = await NaanAsync(waiter);
        var open = await ServedOrderAsync(table, naan);
        var body = new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } } };

        (await Post(waiter, $"/api/orders/{open.Id}/supplemental", body, null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Post(waiter, "/api/orders/999999/supplemental", body, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var refused = await Post(waiter, $"/api/orders/{open.Id}/supplemental", body, Guid.NewGuid());

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await refused.ReadEnvelopeAsync<object>()).Errors.Single().Code.Should().Be(ErrorCodes.BusinessRule);
    }
}
