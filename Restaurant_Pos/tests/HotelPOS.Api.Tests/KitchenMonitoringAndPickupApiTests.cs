using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HotelPOS.Api.Common;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Contracts.Users;
using Xunit;

namespace HotelPOS.Api.Tests;

// Scenarios B & C (HPOS-F002, HPOS-F004): Admin read-only kitchen monitoring, simplified KDS flow, and waiter pickup confirmation.
public sealed class KitchenMonitoringAndPickupApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public KitchenMonitoringAndPickupApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ScenarioB_AdminCanMonitorKitchenDisplay_ButDirectMutationEndpointsAreRejected()
    {
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);

        var order = await SubmitTableOrderAsync(waiter, "T01", takeTwoStations: false);
        var ticketId = order.Tickets.Single().Id;

        // Admin can view active and completed KDS feeds.
        var listRes = await admin.GetAsync("/api/kitchen/orders");
        listRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var listEnv = await listRes.ReadEnvelopeAsync<KitchenTicketListDto>();
        listEnv.Data!.Tickets.Should().Contain(t => t.Id == ticketId && !string.IsNullOrWhiteSpace(t.WaiterName));

        (await admin.GetAsync("/api/kitchen/orders/completed")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Admin cannot mutate ticket status or confirm pickup directly via API.
        foreach (var action in new[] { "accept", "start", "ready", "recall", "complete", "pickup" })
        {
            var res = await admin.PostAsync($"/api/kitchen/orders/{ticketId}/{action}", null);
            res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"Admin monitoring session must not be allowed to POST {action}");
        }

        // Unrelated Admin privileges remain intact.
        (await admin.GetAsync("/api/roles")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Kitchen user retains KitchenOperate permissions, but cannot confirm waiter pickup.
        (await kitchen.PostAsync($"/api/kitchen/orders/{ticketId}/start", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await kitchen.PostAsync($"/api/kitchen/orders/{ticketId}/ready", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await kitchen.PostAsync($"/api/kitchen/orders/{ticketId}/pickup", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await kitchen.PostAsync($"/api/kitchen/orders/{ticketId}/complete", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Multi-role Admin + Kitchen user preserves explicitly authorized KitchenOperate capability.
        var multiUser = "admkit" + Guid.NewGuid().ToString("N")[..6];
        var createRes = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = multiUser,
            DisplayName = "Admin Kitchen",
            Password = ApiFactory.DemoPassword,
            Roles = new[] { Roles.Admin, Roles.Kitchen },
            MustChangePassword = false,
        }, PosJson.Options);
        createRes.StatusCode.Should().Be(HttpStatusCode.Created);

        using var multiClient = await _factory.CreateAuthenticatedClientAsync(multiUser, ApiFactory.DemoPassword);
        (await multiClient.PostAsync($"/api/kitchen/orders/{ticketId}/recall", null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ScenarioC_SimplifiedKitchenFlow_IdempotentTransitions_AndWaiterPickupAcrossStations()
    {
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);

        var order = await SubmitTableOrderAsync(waiter, "T02", takeTwoStations: true);
        order.Tickets.Should().HaveCountGreaterThanOrEqualTo(2);
        var firstTicket = order.Tickets[0];
        var secondTicket = order.Tickets[1];

        // Simplified KDS flow: New -> Start (Preparing) directly, idempotent on duplicate retries.
        var start1 = await (await kitchen.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/start", null)).ReadEnvelopeAsync<KitchenTicketDto>();
        start1.Data!.Status.Should().Be(KitchenOrderStatus.Preparing);
        var start2 = await (await kitchen.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/start", null)).ReadEnvelopeAsync<KitchenTicketDto>();
        start2.Data!.Status.Should().Be(KitchenOrderStatus.Preparing);

        // Preparing -> Ready, idempotent on duplicate retries.
        var ready1 = await (await kitchen.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/ready", null)).ReadEnvelopeAsync<KitchenTicketDto>();
        ready1.Data!.Status.Should().Be(KitchenOrderStatus.Ready);
        var ready2 = await (await kitchen.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/ready", null)).ReadEnvelopeAsync<KitchenTicketDto>();
        ready2.Data!.Status.Should().Be(KitchenOrderStatus.Ready);

        // Partial readiness: second station ticket is still New while first is Ready.
        var pickupFirst1 = await kitchen.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/pickup", null);
        // Kitchen cannot confirm pickup on behalf of the waiter.
        pickupFirst1.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var waiterPickup1 = await waiter.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/pickup", null);
        waiterPickup1.StatusCode.Should().Be(HttpStatusCode.OK);
        (await waiterPickup1.ReadEnvelopeAsync<KitchenTicketDto>()).Data!.Status.Should().Be(KitchenOrderStatus.Completed);

        // Duplicate pickup retry is idempotent.
        var waiterPickup2 = await waiter.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/pickup", null);
        waiterPickup2.StatusCode.Should().Be(HttpStatusCode.OK);
        (await waiterPickup2.ReadEnvelopeAsync<KitchenTicketDto>()).Data!.Status.Should().Be(KitchenOrderStatus.Completed);

        // Order is not Served yet because second ticket is not picked up.
        var midOrder = await (await waiter.GetAsync($"/api/orders/{order.Id}")).ReadEnvelopeAsync<OrderDetailDto>();
        midOrder.Data!.Status.Should().NotBe(OrderStatus.Served);

        // Finish second ticket and confirm waiter pickup -> Order becomes Served & Picked appears in completed list.
        (await kitchen.PostAsync($"/api/kitchen/orders/{secondTicket.Id}/start", null)).EnsureSuccessStatusCode();
        (await kitchen.PostAsync($"/api/kitchen/orders/{secondTicket.Id}/ready", null)).EnsureSuccessStatusCode();
        (await waiter.PostAsync($"/api/kitchen/orders/{secondTicket.Id}/pickup", null)).EnsureSuccessStatusCode();

        var finalOrder = await (await waiter.GetAsync($"/api/orders/{order.Id}")).ReadEnvelopeAsync<OrderDetailDto>();
        finalOrder.Data!.Status.Should().Be(OrderStatus.Served);
        finalOrder.Data.Tickets.Should().OnlyContain(t => t.Status == KitchenOrderStatus.Completed);

        var completed = await (await kitchen.GetAsync("/api/kitchen/orders/completed")).ReadEnvelopeAsync<KitchenTicketListDto>();
        completed.Data!.Tickets.Should().Contain(t => t.Id == firstTicket.Id && t.Status == KitchenOrderStatus.Completed);
        completed.Data.Tickets.Should().Contain(t => t.Id == secondTicket.Id && t.Status == KitchenOrderStatus.Completed);
    }

    private static async Task<OrderDetailDto> SubmitTableOrderAsync(HttpClient client, string tableCode, bool takeTwoStations)
    {
        var map = (await (await client.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await client.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == tableCode);

        var items = new List<OrderItemInput>();
        if (takeTwoStations)
        {
            var byStation = menu.Items
                .GroupBy(i => i.StationId)
                .Take(2)
                .Select(g => g.First())
                .ToList();
            foreach (var entry in byStation)
            {
                items.Add(ToInput(menu, entry));
            }
        }
        else
        {
            items.Add(ToInput(menu, menu.Items.First()));
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = table.Id,
                GuestCount = 2,
                Items = items,
                Submit = true,
            }, options: PosJson.Options),
        };
        req.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var res = await client.SendAsync(req);
        res.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await res.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
    }

    private static OrderItemInput ToInput(MenuDto menu, MenuEntryDto entry) => new()
    {
        MenuItemId = entry.Id,
        Quantity = 1,
        ModifierOptionIds = menu.ModifierGroups
            .Where(g => entry.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0)
            .Select(g => g.Options.First().Id)
            .ToList(),
    };
}
