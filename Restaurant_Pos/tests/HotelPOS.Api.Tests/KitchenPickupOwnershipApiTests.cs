using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Application.Common;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Api.Tests;

// Final gap closure (SEC-005 / KIT-003): who may confirm that a Ready ticket was picked up. The waiter who owns the order, or a holder of
// orders.edit.any (the Manager). Another waiter is refused on the per-ticket pickup AND on the bulk serve; the manager's confirmation is recorded
// as a ManagerOverride in the ticket and in the audit trail, the owner's as a WaiterPickup.
public sealed class KitchenPickupOwnershipApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public KitchenPickupOwnershipApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private async Task<(OrderDetailDto Order, OrderTicketDto Ticket)> ReadyOrderAsync(HttpClient waiter, HttpClient kitchen, string tableCode)
    {
        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == tableCode);
        var entry = menu.Items.First();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = table.Id,
                GuestCount = 2,
                Submit = true,
                Items = new List<OrderItemInput>
                {
                    new()
                    {
                        MenuItemId = entry.Id,
                        Quantity = 1,
                        ModifierOptionIds = menu.ModifierGroups.Where(g => entry.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0).Select(g => g.Options.First().Id).ToList(),
                    },
                },
            }, options: PosJson.Options),
        };
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var created = await waiter.SendAsync(request);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = (await created.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        var ticket = order.Tickets.Single();
        (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
        (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        return (order, ticket);
    }

    private async Task<List<string?>> AuditValuesAsync(string action, string entityId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AuditLogs.AsNoTracking().Where(a => a.Action == action && a.EntityId == entityId).Select(a => a.NewValues).ToListAsync();
    }

    [Fact]
    public async Task AnotherWaiter_CannotConfirmPickup_PerTicketOrInBulk_AndTheTicketStaysReady()
    {
        using var owner = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var other = await _factory.CreateAuthenticatedClientAsync("waiter2", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var (order, ticket) = await ReadyOrderAsync(owner, kitchen, "T03");

        var single = await other.PostAsync($"/api/kitchen/orders/{ticket.Id}/pickup", null);
        var bulk = await other.PostAsync($"/api/orders/{order.Id}/serve", null);

        single.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        bulk.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var after = (await (await owner.GetAsync($"/api/orders/{order.Id}")).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        after.Tickets.Single().Status.Should().Be(KitchenOrderStatus.Ready, "a refused pickup changes nothing");
        (await AuditValuesAsync("KitchenTicket.Completed", ticket.Id.ToString())).Should().BeEmpty();
    }

    [Fact]
    public async Task TheOwningWaiter_ConfirmsPickup_AsAWaiterPickup()
    {
        using var owner = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var (_, ticket) = await ReadyOrderAsync(owner, kitchen, "T04");

        var done = await owner.PostAsync($"/api/kitchen/orders/{ticket.Id}/pickup", null);

        done.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = (await done.ReadEnvelopeAsync<KitchenTicketDto>()).Data!;
        dto.Status.Should().Be(KitchenOrderStatus.Completed);
        dto.PickupKind.Should().Be(PickupKind.WaiterPickup);
    }

    [Fact]
    public async Task AManagerMayConfirmAnotherWaitersPickup_ItIsRecordedAndAuditedAsAnOverride()
    {
        using var owner = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var (_, ticket) = await ReadyOrderAsync(owner, kitchen, "T05");

        var done = await manager.PostAsync($"/api/kitchen/orders/{ticket.Id}/pickup", null);

        done.StatusCode.Should().Be(HttpStatusCode.OK);
        (await done.ReadEnvelopeAsync<KitchenTicketDto>()).Data!.PickupKind.Should().Be(PickupKind.ManagerOverride);
        var audit = await AuditValuesAsync("KitchenTicket.Completed", ticket.Id.ToString());
        audit.Should().ContainSingle().Which.Should().Contain("\"pickupKind\":\"ManagerOverride\"");
    }

    [Fact]
    public async Task AManagersBulkServe_OfAnotherWaitersOrder_IsAuditedWithItsPickupKind()
    {
        using var owner = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var (order, _) = await ReadyOrderAsync(owner, kitchen, "T06");

        var served = await manager.PostAsync($"/api/orders/{order.Id}/serve", null);

        served.StatusCode.Should().Be(HttpStatusCode.OK);
        var audit = await AuditValuesAsync("Order.Served", order.Id.ToString());
        audit.Should().ContainSingle().Which.Should().Contain("\"pickupKind\":\"ManagerOverride\"");
    }
}
