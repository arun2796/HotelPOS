using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Billing;
using HotelPOS.Domain.Floor;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Api.Tests;

public class TableChairOrderAcceptanceTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public TableChairOrderAcceptanceTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Acceptance_SeededTables_IncludeA4_B5_C6_D4_Enabled_And_EtoH_Disabled()
    {
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var map = (await (await manager.GetAsync("/api/tables?includeInactive=true")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var all = map.Sections.SelectMany(s => s.Tables).ToList();

        all.Single(t => t.Code == "A").Should().Match<TableDto>(t => t.IsActive && t.TotalChairCount == 4 && t.Chairs.Count == 4);
        all.Single(t => t.Code == "B").Should().Match<TableDto>(t => t.IsActive && t.TotalChairCount == 5 && t.Chairs.Count == 5);
        all.Single(t => t.Code == "C").Should().Match<TableDto>(t => t.IsActive && t.TotalChairCount == 6 && t.Chairs.Count == 6);
        all.Single(t => t.Code == "D").Should().Match<TableDto>(t => t.IsActive && t.TotalChairCount == 4 && t.Chairs.Count == 4);
        foreach (var code in new[] { "E", "F", "G", "H" })
        {
            all.Single(t => t.Code == code).IsActive.Should().BeFalse();
        }
    }

    [Fact]
    public async Task Acceptance_ChairPartyFlow_SignalRSync_Conflict_OccupiedLock_AndSelectiveRelease()
    {
        var managerLogin = await _factory.LoginAsync("manager1", ApiFactory.DemoPassword, deviceName: "ADMIN-10");
        await using var hub = _factory.CreateHubConnection(managerLogin.AccessToken);
        var chairEvents = new List<ChairStatusChangedEvent>();
        var signal = new SemaphoreSlim(0);
        hub.On<ChairStatusChangedEvent>(HubEvents.ChairStatusChanged, e =>
        {
            lock (chairEvents) { chairEvents.Add(e); }
            signal.Release();
        });
        await hub.StartReadyAsync();

        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var manager = Client(managerLogin);
        // Phase 10: a UPI payment needs the cashier's open shift on a terminal (SHIFT_REQUIRED, BD-29); the helper opens one.
        var cashier = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILLING-01");
        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);

        var tableA = await FindTableAsync(waiter, "A");
        var menu = await MenuAsync(waiter);
        var naan = menu.Items.First(i => i.Name == "Butter Naan");

        // 1. Waiter 1 starts Party 1 on Chairs 1 & 3 -> SignalR notifies Device 2, KOT formatted cleanly
        var p1Resp = await PostJsonAsync(waiter, $"/api/tables/{tableA.Id}/orders", new CreateTableOrderRequest
        {
            ChairNumbers = new[] { 1, 3 },
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 2 } },
            Submit = true,
        }, Guid.NewGuid());
        p1Resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order1 = (await p1Resp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        order1.ChairNumbers.Should().Equal(1, 3);

        // One event per chair arrives separately: wait until both chairs were reported (a single signal was not enough and made this test flaky).
        for (var waited = 0; waited < 100; waited++)
        {
            lock (chairEvents)
            {
                if (chairEvents.Where(e => e.TableCode == "A" && e.Status == ChairStatus.Occupied).Select(e => e.ChairNumber).Intersect(new[] { 1, 3 }).Count() == 2)
                {
                    break;
                }
            }

            await signal.WaitAsync(TimeSpan.FromMilliseconds(100));
        }

        lock (chairEvents)
        {
            chairEvents.Where(e => e.TableCode == "A" && e.Status == ChairStatus.Occupied).Select(e => e.ChairNumber).Should().Contain(new[] { 1, 3 });
        }

        var kot = (await (await waiter.GetAsync($"/api/print/kot/{order1.Tickets[0].Id}")).ReadEnvelopeAsync<KitchenTicketDocument>()).Data!;
        kot.KotHeader.Should().StartWith($"Table A - Bill A - Chairs 1,3 - Order #{order1.OrderNumber}");

        // 2. Waiter 2 (manager) opens a separate independent order on free Chair 2
        var p2Resp = await PostJsonAsync(manager, $"/api/tables/{tableA.Id}/orders", new CreateTableOrderRequest
        {
            ChairNumbers = new[] { 2 },
            GuestCount = 1,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        p2Resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order2 = (await p2Resp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        order2.Id.Should().NotBe(order1.Id);
        order2.ChairNumbers.Should().Equal(2);

        // 3. Attempting to take already-occupied Chair 1 returns 409 Conflict
        var conflictResp = await PostJsonAsync(manager, $"/api/tables/{tableA.Id}/orders", new CreateTableOrderRequest
        {
            ChairNumbers = new[] { 1 },
            GuestCount = 1,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        conflictResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 4. Blocking chair count resize & deactivation while chairs are occupied
        var updatedA = await FindTableAsync(manager, "A");
        updatedA.OccupancyLabel.Should().Be("A 3/4");
        var resizeResp = await manager.PutAsJsonAsync($"/api/tables/{tableA.Id}", new UpdateTableRequest
        {
            Code = updatedA.Code,
            Name = updatedA.Name,
            SectionId = updatedA.SectionId,
            Capacity = 6,
            ChairCount = 6,
            IsActive = true,
            RowVersion = updatedA.RowVersion,
        }, PosJson.Options);
        resizeResp.IsSuccessStatusCode.Should().BeFalse();

        var disableResp = await manager.DeleteAsync($"/api/tables/{tableA.Id}");
        disableResp.IsSuccessStatusCode.Should().BeFalse();

        // 5. Serve & settle ONLY Party 1's bill -> Chairs 1,3 become PaidSeated, then Free once it departs, while Chair 2 stays Occupied
        foreach (var ticket in order1.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        }
        (await waiter.PostAsync($"/api/orders/{order1.Id}/serve", null)).EnsureSuccessStatusCode();

        var billReq = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order1.Id}/bill");
        billReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var bill1 = (await (await waiter.SendAsync(billReq)).ReadEnvelopeAsync<BillDetailDto>()).Data!;

        var afterBillReq = await FindTableAsync(waiter, "A");
        afterBillReq.Chairs.Single(c => c.Number == 1).Status.Should().Be(ChairStatus.AwaitingBill);
        afterBillReq.Chairs.Single(c => c.Number == 3).Status.Should().Be(ChairStatus.AwaitingBill);
        afterBillReq.Chairs.Single(c => c.Number == 2).Status.Should().Be(ChairStatus.Occupied);

        var payReq = new HttpRequestMessage(HttpMethod.Post, $"/api/billing/{bill1.Id}/payments")
        {
            Content = JsonContent.Create(new AddPaymentRequest { PaymentMethodId = 3, Amount = bill1.GrandTotal, Reference = "UPI-9876543210", RowVersion = bill1.RowVersion }, options: PosJson.Options),
        };
        payReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        (await cashier.SendAsync(payReq)).EnsureSuccessStatusCode();

        var afterSettle = await FindTableAsync(waiter, "A");
        // Paying is not leaving (BD-01): the paid party still sits on chairs 1 and 3 until it is marked departed.
        afterSettle.Chairs.Single(c => c.Number == 1).Status.Should().Be(ChairStatus.PaidSeated);
        afterSettle.Chairs.Single(c => c.Number == 3).Status.Should().Be(ChairStatus.PaidSeated);
        afterSettle.Chairs.Single(c => c.Number == 2).Status.Should().Be(ChairStatus.Occupied);
        afterSettle.OccupancyLabel.Should().Be("A 3/4");

        (await waiter.PostAsync($"/api/orders/{order1.Id}/departed", null)).EnsureSuccessStatusCode();

        var afterDeparture = await FindTableAsync(waiter, "A");
        afterDeparture.Chairs.Single(c => c.Number == 1).Status.Should().Be(ChairStatus.Free);
        afterDeparture.Chairs.Single(c => c.Number == 3).Status.Should().Be(ChairStatus.Free);
        afterDeparture.Chairs.Single(c => c.Number == 2).Status.Should().Be(ChairStatus.Occupied);
        afterDeparture.OccupancyLabel.Should().Be("A 1/4");

        // Cleanup Party 2
        (await manager.PostAsJsonAsync($"/api/orders/{order2.Id}/cancel", new CancelOrderRequest { Reason = "Test cleanup" }, PosJson.Options)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Acceptance_JoinAndUnjoinTables_BlocksUnjoinWhileOrderOpen()
    {
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var tableC = await FindTableAsync(manager, "C");
        var tableD = await FindTableAsync(manager, "D");
        var menu = await MenuAsync(manager);
        var naan = menu.Items.First(i => i.Name == "Butter Naan");

        var joinResp = await manager.PostAsJsonAsync("/api/tables/join", new JoinTablesRequest { PrimaryTableId = tableC.Id, TableIds = new[] { tableD.Id } }, PosJson.Options);
        joinResp.EnsureSuccessStatusCode();
        var joined = (await joinResp.ReadEnvelopeAsync<TableJoinDto>()).Data!;
        joined.TableCodes.Should().Contain(new[] { "C", "D" });

        // Open order on primary table C
        var orderResp = await PostJsonAsync(manager, $"/api/tables/{tableC.Id}/orders", new CreateTableOrderRequest
        {
            ChairNumbers = new[] { 1 },
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        orderResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = (await orderResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;

        // Unjoin must be blocked while order is open
        var blockedUnjoin = await manager.PostAsJsonAsync("/api/tables/unjoin", new UnjoinTablesRequest { PrimaryTableId = tableC.Id }, PosJson.Options);
        blockedUnjoin.IsSuccessStatusCode.Should().BeFalse();

        // Cancel order -> Unjoin succeeds
        (await manager.PostAsJsonAsync($"/api/orders/{order.Id}/cancel", new CancelOrderRequest { Reason = "Done" }, PosJson.Options)).EnsureSuccessStatusCode();
        var unjoinResp = await manager.PostAsJsonAsync("/api/tables/unjoin", new UnjoinTablesRequest { PrimaryTableId = tableC.Id }, PosJson.Options);
        unjoinResp.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Acceptance_SplitOrder_ByChairAndEqualShare_PreservesExactTotal()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var tableB = await FindTableAsync(waiter, "B");
        var menu = await MenuAsync(waiter);
        var biryani = menu.Items.First(i => i.Name == "Chicken Biryani");
        var reqMods = menu.ModifierGroups.Where(g => biryani.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0).Select(g => g.Options.First().Id).ToList();
        var naan = menu.Items.First(i => i.Name == "Butter Naan");

        var c1 = tableB.Chairs.Single(c => c.Number == 1);
        var c2 = tableB.Chairs.Single(c => c.Number == 2);
        var orderResp = await PostJsonAsync(waiter, $"/api/tables/{tableB.Id}/orders", new CreateTableOrderRequest
        {
            ChairIds = new[] { c1.Id, c2.Id },
            GuestCount = 2,
            Items = new[]
            {
                new OrderItemInput { MenuItemId = biryani.Id, Quantity = 1, ChairId = c1.Id, ModifierOptionIds = reqMods },
                new OrderItemInput { MenuItemId = naan.Id, Quantity = 2, ChairId = c2.Id },
            },
            Submit = true,
        }, Guid.NewGuid());
        orderResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order = (await orderResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        var originalTotal = order.ApproxSubtotal;

        // Split ByChair (Chair 2 -> separate child order)
        var byChairResp = await waiter.PostAsJsonAsync($"/api/orders/{order.Id}/split", new SplitOrderRequest
        {
            Mode = SplitOrderMode.ByChair,
            SelectedChairIds = new[] { c2.Id },
        }, PosJson.Options);
        byChairResp.EnsureSuccessStatusCode();
        var splitResult = (await byChairResp.ReadEnvelopeAsync<SplitOrderResponseDto>()).Data!;
        splitResult.ChildOrders.Should().ContainSingle();
        (splitResult.SourceOrder.ApproxSubtotal + splitResult.ChildOrders[0].ApproxSubtotal).Should().Be(originalTotal);

        // Phase 5 (BD-28, FLR-009): an order is no longer split equally (it rewrote the dishes); that is a bill split. The request is refused and nothing changes.
        var preEqualTotal = splitResult.SourceOrder.ApproxSubtotal;
        var equalResp = await waiter.PostAsJsonAsync($"/api/orders/{order.Id}/split", new SplitOrderRequest
        {
            Mode = SplitOrderMode.EqualShare,
            Parts = 3,
        }, PosJson.Options);
        equalResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await equalResp.ReadEnvelopeAsync<SplitOrderResponseDto>()).Errors.Should().Contain(e => e.Code == "USE_BILL_SPLIT");
        var afterRefusal = (await (await waiter.GetAsync($"/api/orders/{order.Id}")).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        afterRefusal.ApproxSubtotal.Should().Be(preEqualTotal);

        // Cleanup via manager
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        foreach (var id in new[] { order.Id, splitResult.ChildOrders[0].Id })
        {
            await manager.PostAsJsonAsync($"/api/orders/{id}/cancel", new CancelOrderRequest { Reason = "Cleanup" }, PosJson.Options);
        }
    }

    [Fact]
    public async Task Acceptance_OrderEditLock_Waitlist_AutoRelease_AndFloorReport()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var tableD = await FindTableAsync(waiter, "D");
        var menu = await MenuAsync(waiter);
        var naan = menu.Items.First(i => i.Name == "Butter Naan");

        // 1. Order edit lock ("in use by Waiter")
        var orderResp = await PostJsonAsync(waiter, $"/api/tables/{tableD.Id}/orders", new CreateTableOrderRequest
        {
            ChairNumbers = new[] { 3 },
            GuestCount = 1,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        var order = (await orderResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;

        (await waiter.PostAsync($"/api/orders/{order.Id}/lock", null)).EnsureSuccessStatusCode();
        var lockConflict = await manager.PostAsync($"/api/orders/{order.Id}/lock", null);
        lockConflict.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await waiter.PostAsync($"/api/orders/{order.Id}/unlock", null)).EnsureSuccessStatusCode();
        await manager.PostAsJsonAsync($"/api/orders/{order.Id}/cancel", new CancelOrderRequest { Reason = "Cleanup" }, PosJson.Options);

        // 2. Reservation on chairs 1,2 + Waitlist + Auto-release overdue reservation past grace period
        var now = DateTime.UtcNow;
        var resResp = await manager.PostAsJsonAsync("/api/reservations", new CreateReservationRequest
        {
            TableId = tableD.Id,
            CustomerName = "Priya",
            CustomerPhone = "9876543210",
            PartySize = 2,
            ChairNumbers = new[] { 1, 2 },
            StartTimeUtc = now.AddMinutes(-25), // past 15-min grace period (within 1h past create window)
            EndTimeUtc = now.AddMinutes(35),
        }, PosJson.Options);
        resResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdRes = (await resResp.ReadEnvelopeAsync<ReservationDto>()).Data!;

        var autoReleaseResp = await manager.PostAsync("/api/reservations/auto-release", null);
        autoReleaseResp.EnsureSuccessStatusCode();
        var fetchedRes = (await (await manager.GetAsync($"/api/reservations/{createdRes.Id}")).ReadEnvelopeAsync<ReservationDto>()).Data!;
        fetchedRes.Status.Should().Be(ReservationStatus.AutoReleased);

        var afterReleaseD = await FindTableAsync(manager, "D");
        afterReleaseD.Chairs.Single(c => c.Number == 1).Status.Should().Be(ChairStatus.Free);
        afterReleaseD.Chairs.Single(c => c.Number == 2).Status.Should().Be(ChairStatus.Free);

        // Waitlist add + list + seat
        var wlResp = await manager.PostAsJsonAsync("/api/reservations/waitlist", new CreateWaitlistRequest
        {
            CustomerName = "Arjun",
            CustomerPhone = "9998887776",
            GuestCount = 3,
        }, PosJson.Options);
        wlResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var wl = (await wlResp.ReadEnvelopeAsync<WaitlistEntryDto>()).Data!;
        (await manager.PostAsJsonAsync($"/api/reservations/waitlist/{wl.Id}/seat", new SeatWaitlistRequest { TableId = tableD.Id }, PosJson.Options)).EnsureSuccessStatusCode();

        // Seating the waitlist party is real now (FLR-019): it holds 3 chairs of table D as a draft group. Clean it up so the shared demo table is free again.
        var seatedD = (await (await manager.GetAsync($"/api/tables/{tableD.Id}")).ReadEnvelopeAsync<TableDetailDto>()).Data!.Table;
        seatedD.OccupiedChairCount.Should().Be(3);
        var seatedOrderId = seatedD.BillLetters.Single(b => b.State != BillLetterState.Free).OrderId!.Value;
        (await manager.PostAsJsonAsync($"/api/orders/{seatedOrderId}/cancel", new CancelOrderRequest { Reason = "Test cleanup" }, PosJson.Options)).EnsureSuccessStatusCode();

        // 3. Floor performance report returns rows
        var reportResp = await manager.GetAsync("/api/reports/floor-performance");
        reportResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = (await reportResp.ReadEnvelopeAsync<List<FloorPerformanceRowDto>>()).Data!;
        rows.Should().NotBeEmpty();
    }

    private HttpClient Client(Contracts.Auth.LoginResponse login)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    private static async Task<TableDto> FindTableAsync(HttpClient client, string code)
    {
        var map = (await (await client.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        return map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == code);
    }

    private static async Task<MenuDto> MenuAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;

    private static Task<HttpResponseMessage> PostJsonAsync<T>(HttpClient client, string url, T body, Guid key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: PosJson.Options) };
        request.Headers.Add(PosHeaders.IdempotencyKey, key.ToString());
        return client.SendAsync(request);
    }
}
