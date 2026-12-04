using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Api.Tests;

// Phase 5 Task 5 (MT7, BD-27): preview, then combine; the old merge route still answers (marked deprecated) with the same rules.
public class ConsolidationApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public ConsolidationApiTests(ApiFactory factory)
    {
        _factory = factory;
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

    private static async Task<OrderDetailDto> SentOrderAsync(HttpClient waiter, TableDto table, MenuEntryDto item, int guests)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = table.Id, GuestCount = guests, Submit = true,
                Items = new[] { new OrderItemInput { MenuItemId = item.Id, Quantity = 1 } },
            }, options: PosJson.Options),
        };
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var response = await waiter.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
    }

    private static async Task<MenuEntryDto> ItemAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!.Items
            .First(i => i.IsAvailable && i.ModifierGroupIds.Count == 0 && i.Price > 0 && i.StockMode == StockTrackingMode.None);

    [Fact]
    public async Task PreviewThenCombine_MovesTheDishes_KeepsTheTicketNumbers_AndNeedsAReason()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var item = await ItemAsync(waiter);
        var a = await NewTableAsync("GCA");
        var b = await NewTableAsync("GCB");
        var target = await SentOrderAsync(waiter, a, item, guests: 2);
        var source = await SentOrderAsync(waiter, b, item, guests: 3);

        var previewResponse = await waiter.GetAsync($"/api/orders/consolidation-preview?targetOrderId={target.Id}&sourceOrderIds={source.Id}");
        previewResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var preview = (await previewResponse.ReadEnvelopeAsync<ConsolidationPreviewDto>()).Data!;
        preview.CanConsolidate.Should().BeTrue();
        preview.LinesMoved.Should().Be(1);
        preview.GuestsAfter.Should().Be(5);
        preview.RowVersions.Keys.Should().BeEquivalentTo(new[] { target.Id, source.Id });

        var noReason = await Post(waiter, "/api/orders/consolidate", new ConsolidateOrdersRequest { TargetOrderId = target.Id, SourceOrderIds = new[] { source.Id }, RowVersions = preview.RowVersions, Reason = " " });
        noReason.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var noVersions = await Post(waiter, "/api/orders/consolidate", new ConsolidateOrdersRequest { TargetOrderId = target.Id, SourceOrderIds = new[] { source.Id }, Reason = "joined" });
        noVersions.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the new route needs the versions the screen saw");

        var combined = await Post(waiter, "/api/orders/consolidate", new ConsolidateOrdersRequest { TargetOrderId = target.Id, SourceOrderIds = new[] { source.Id }, RowVersions = preview.RowVersions, Reason = "Friends joined" });
        combined.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = (await combined.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        result.GuestCount.Should().Be(5);
        result.Tickets.Select(t => t.TicketNumber).Should().Contain(source.Tickets.Single().TicketNumber, "the KOT keeps its number");

        var sourceAfter = (await (await waiter.GetAsync($"/api/orders/{source.Id}")).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        sourceAfter.Status.Should().Be(OrderStatus.Cancelled);

        (await waiter.PostAsJsonAsync($"/api/orders/{target.Id}/cancel", new CancelOrderRequest { Reason = "test cleanup" }, PosJson.Options)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task TheOldMergeRoute_StillWorks_AndSaysItIsDeprecated()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var item = await ItemAsync(waiter);
        var target = await SentOrderAsync(waiter, await NewTableAsync("GCC"), item, guests: 1);
        var source = await SentOrderAsync(waiter, await NewTableAsync("GCD"), item, guests: 1);

        var merged = await Post(waiter, "/api/orders/merge", new MergeOrdersRequest { TargetOrderId = target.Id, SourceOrderId = source.Id });

        merged.StatusCode.Should().Be(HttpStatusCode.OK);
        merged.Headers.TryGetValues("Deprecation", out var values).Should().BeTrue();
        values!.Should().Contain("true");
        (await waiter.PostAsJsonAsync($"/api/orders/{target.Id}/cancel", new CancelOrderRequest { Reason = "test cleanup" }, PosJson.Options)).EnsureSuccessStatusCode();
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, body.GetType(), options: PosJson.Options) };
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }
}
