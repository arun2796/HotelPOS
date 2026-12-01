using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Api.Tests;

/// <summary>Phase 8. Own class (own database): the race books 14 free tables and drains an item, which other test classes must not see.</summary>
public class StockRaceApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public StockRaceApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    // Phase 8: the last-portions race at scale. 14 captains at once, 14 different tables, each ordering 1 or 2 of an item with 9 left.
    // Whatever the interleaving: nothing is oversold, every accepted portion is on the ledger, and accepted + left = 9.
    [Fact]
    public async Task FourteenCaptainsRacingForNinePortions_NeverOversell_AndTheLedgerMatches()
    {
        const int opening = 9;
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var tables = map.Sections.SelectMany(s => s.Tables).Where(t => t.Status == TableStatus.Available).Take(14).ToList();
        tables.Should().HaveCount(14, "the demo floor has enough free tables for the race");
        var item = (await MenuAsync(waiter)).Items.Last(i => i.Name != "Butter Naan" && i.IsAvailable && i.ModifierGroupIds.Count == 0);
        (await kitchen.PatchAsJsonAsync($"/api/menu-items/{item.Id}/stock",
            new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = opening }, PosJson.Options)).StatusCode.Should().Be(HttpStatusCode.OK);
        var random = new Random(14);
        var quantities = tables.Select(_ => random.Next(1, 3)).ToList();

        var responses = await Task.WhenAll(tables.Select((table, i) => SendAsync(waiter, "/api/orders", new CreateOrderRequest
        {
            TableId = table.Id, GuestCount = 1, Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = item.Id, Quantity = quantities[i] } },
        })));

        var accepted = responses.Select((r, i) => (Created: r.StatusCode == HttpStatusCode.Created, Quantity: quantities[i])).Where(x => x.Created).Sum(x => x.Quantity);
        var left = await StockAsync(waiter, item.Id);
        left.Should().BeGreaterThanOrEqualTo(0, "stock never goes negative");
        (accepted + left).Should().Be(opening, "every accepted portion is taken from the count exactly once, every refused one takes nothing");
        responses.Where(r => r.StatusCode != HttpStatusCode.Created).Should().OnlyContain(r => (int)r.StatusCode >= 400 && (int)r.StatusCode < 500, "a refused order is a clean business refusal, never a server error");
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var reserved = await db.StockMovements.Where(m => m.MenuItemId == item.Id && m.Type == StockMovementType.OrderReservation).SumAsync(m => m.QuantityChanged);
        reserved.Should().Be(-accepted, "the ledger shows exactly what was accepted");
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, body.GetType(), options: PosJson.Options) };
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private static async Task<MenuDto> MenuAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;

    private static async Task<int?> StockAsync(HttpClient client, int itemId) =>
        (await MenuAsync(client)).Items.Single(i => i.Id == itemId).StockRemaining;
}
