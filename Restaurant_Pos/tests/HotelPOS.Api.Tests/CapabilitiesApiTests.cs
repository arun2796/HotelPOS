using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Api.Tests;

// Phase 19 (SEC-008, Phase 12): what each of the five default roles may do with one order and one bill, as the server says it. The clients
// draw their buttons from these lists, so a role that is told "yes" here must also be allowed by the command (the command rules themselves
// are covered in the Application tests); the other direction is checked for the buttons that matter (serve, void).
public class CapabilitiesApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public CapabilitiesApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private Task<HttpClient> As(string user) =>
        _factory.CreateAuthenticatedClientAsync(user, user == "admin" ? ApiFactory.AdminPassword : ApiFactory.DemoPassword);

    // A dine-in order taken by waiter1; the kitchen has cooked it ("Ready"), and it is served when asked.
    private async Task<OrderDetailDto> OrderAsync(string tableCode, bool serve)
    {
        var waiter = await As("waiter1");
        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var entry = menu.Items.Single(i => i.Name == "Masala Chai");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == tableCode).Id,
                GuestCount = 1,
                Submit = true,
                Items = new[] { new OrderItemInput { MenuItemId = entry.Id, Quantity = 1 } },
            }, options: PosJson.Options),
        };
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var order = (await (await waiter.SendAsync(request)).ReadEnvelopeAsync<OrderDetailDto>()).Data!;

        var kitchen = await As("kitchen1");
        foreach (var ticket in order.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        }

        if (serve)
        {
            (await waiter.PostAsync($"/api/orders/{order.Id}/serve", null)).EnsureSuccessStatusCode();
        }

        return (await (await waiter.GetAsync($"/api/orders/{order.Id}")).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
    }

    private async Task<CapabilitiesDto> OrderCapsAsync(string user, int orderId)
    {
        var response = await (await As(user)).GetAsync($"/api/orders/{orderId}/capabilities");
        var envelope = await response.ReadEnvelopeAsync<CapabilitiesDto>();
        envelope.Success.Should().BeTrue($"{user}: {envelope.Message}");
        envelope.Data!.EntityType.Should().Be("Order");
        envelope.Data.EntityId.Should().Be(orderId);
        return envelope.Data;
    }

    [Fact]
    public async Task ReadyOrder_OnlyThePickupHoldersMayServe_AndAdminCashierAndKitchenMayNot()
    {
        var order = await OrderAsync("T01", serve: false);

        (await OrderCapsAsync("waiter1", order.Id)).Has(OrderActions.Serve).Should().BeTrue("the owning waiter holds kitchen.pickup and orders.create");
        (await OrderCapsAsync("manager1", order.Id)).Has(OrderActions.Serve).Should().BeTrue();
        foreach (var user in new[] { "admin", "cashier1", "kitchen1" })
        {
            (await OrderCapsAsync(user, order.Id)).Has(OrderActions.Serve).Should().BeFalse($"{user} does not hold both orders.create and kitchen.pickup (Phase 8 / SEC-005)");
        }

        // The command agrees with the list for the roles that are told no.
        (await (await As("cashier1")).PostAsync($"/api/orders/{order.Id}/serve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await As("admin")).PostAsync($"/api/orders/{order.Id}/serve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ServedOrder_CapabilitiesFollowRoleAndOwnership()
    {
        var order = await OrderAsync("T02", serve: true);

        var owner = await OrderCapsAsync("waiter1", order.Id);
        owner.Actions.Should().Contain(new[] { OrderActions.AddItems, OrderActions.RequestBill });
        owner.Actions.Should().NotContain(new[] { OrderActions.Serve, OrderActions.WithdrawBill, OrderActions.AddSupplemental }, "served, no bill yet, not paid");

        var manager = await OrderCapsAsync("manager1", order.Id);
        manager.Actions.Should().Contain(new[] { OrderActions.AddItems, OrderActions.RequestBill }, "a manager holds orders.edit.any");

        (await OrderCapsAsync("kitchen1", order.Id)).Actions.Should().BeEmpty("the kitchen holds neither orders.create nor orders.edit.any");

        // Another waiter may not even read the order while AllowAnyWaiterToEditOrders is off (same visibility as GET api/orders/{id}).
        var other = await (await As("waiter2")).GetAsync($"/api/orders/{order.Id}/capabilities");
        other.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task OrderWithAnUnknownId_Is404_ForEveryRole()
    {
        foreach (var user in new[] { "admin", "manager1", "waiter1", "kitchen1", "cashier1" })
        {
            (await (await As(user)).GetAsync("/api/orders/987654/capabilities")).StatusCode.Should().Be(HttpStatusCode.NotFound, user);
        }
    }

    [Fact]
    public async Task Bill_CapabilitiesDifferForCashierManagerWaiterAndAdmin_AndTheKitchenMayNotAsk()
    {
        var bill = await ApiScenario.BillForAsync(_factory, "T03");

        async Task<IReadOnlyList<string>> Actions(string user)
        {
            var response = await (await As(user)).GetAsync($"/api/bills/{bill.Id}/capabilities");
            response.StatusCode.Should().Be(HttpStatusCode.OK, user);
            var dto = (await response.ReadEnvelopeAsync<CapabilitiesDto>()).Data!;
            dto.EntityType.Should().Be("Bill");
            dto.EntityId.Should().Be(bill.Id);
            return dto.Actions;
        }

        var cashier = await Actions("cashier1");
        cashier.Should().Contain(new[] { BillActions.Claim, BillActions.Discount, BillActions.Customer, BillActions.Finalize, BillActions.Split, BillActions.Pay, BillActions.Print });
        cashier.Should().Contain(BillActions.Void + BillActions.ApprovalSuffix, "the cashier may start a void but a manager must approve it");
        cashier.Should().NotContain(BillActions.Void);

        var manager = await Actions("manager1");
        manager.Should().Contain(BillActions.Void, "the manager holds billing.void");
        manager.Should().NotContain(BillActions.Void + BillActions.ApprovalSuffix);

        (await Actions("waiter1")).Should().Equal(new[] { BillActions.Print }, "a waiter sees the bill and may print it, nothing else");

        var admin = await Actions("admin");
        admin.Should().Contain(new[] { BillActions.Pay, BillActions.Void, BillActions.Discount });

        (await (await As("kitchen1")).GetAsync($"/api/bills/{bill.Id}/capabilities")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "bills.view is not a kitchen permission");
        (await (await As("cashier1")).GetAsync("/api/bills/987654/capabilities")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Capabilities_RequireASignedInUser()
    {
        using var anonymous = _factory.CreateClient();

        (await anonymous.GetAsync("/api/orders/1/capabilities")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/bills/1/capabilities")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
