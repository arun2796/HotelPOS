using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Common;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;
using HotelPOS.Contracts.Users;

namespace HotelPOS.Api.Tests;

public sealed class FloorOverviewApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public FloorOverviewApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MyTables_IsolatesByAuthenticatedWaiter_UpdatesOnTransfer_AndDisappearsOnSettle()
    {
        var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        var waiterBCreate = await admin.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = "waiter_b_f001",
            DisplayName = "Waiter B",
            Password = ApiFactory.DemoPassword,
            Roles = new[] { Roles.Waiter },
            MustChangePassword = false,
        }, PosJson.Options);
        waiterBCreate.StatusCode.Should().Be(HttpStatusCode.Created);
        var waiterB = (await waiterBCreate.ReadEnvelopeAsync<UserDto>()).Data!;

        var waiterA = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var waiterBClient = await _factory.CreateAuthenticatedClientAsync("waiter_b_f001", ApiFactory.DemoPassword);
        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var cashier = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILL-F001");

        var map = (await (await waiterA.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiterA.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var entry = menu.Items.First();
        var modifiers = menu.ModifierGroups
            .Where(g => entry.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0)
            .Select(g => g.Options.First().Id)
            .ToList();

        var t01 = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == "T01");
        var t02 = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == "T02");
        var t04 = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == "T04");

        // Waiter A opens T01 & T04; Waiter B opens T02.
        var o1 = await CreateOrderAsync(waiterA, t01.Id, entry.Id, modifiers, guests: 2);
        var o4 = await CreateOrderAsync(waiterA, t04.Id, entry.Id, modifiers, guests: 3);
        var o2 = await CreateOrderAsync(waiterBClient, t02.Id, entry.Id, modifiers, guests: 2);

        // Kitchen marks T01 ready so ReadyItemCount populates for Waiter A only.
        foreach (var ticket in o1.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        }

        var myA = (await (await waiterA.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        var myB = (await (await waiterBClient.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;

        myA.TableCount.Should().Be(2);
        myA.Tables.Select(t => t.TableCode).Should().BeEquivalentTo("T01", "T04");
        myA.Tables.Single(t => t.TableCode == "T01").ReadyItemCount.Should().BeGreaterThan(0);
        myA.ReadyItemCount.Should().BeGreaterThan(0);

        myB.TableCount.Should().Be(1);
        myB.Tables.Single().TableCode.Should().Be("T02");
        myB.Tables.Single().ReadyItemCount.Should().Be(0);

        // Dashboard counters use the exact same dataset.
        var myDayA = (await (await waiterA.GetAsync("/api/reports/my-day")).ReadEnvelopeAsync<WaiterDashboardDto>()).Data!;
        myDayA.TablesServing.Should().Be(myA.TableCount);

        // Reassign T04 from Waiter A to Waiter B.
        var transferResp = await admin.PostAsJsonAsync($"/api/orders/{o4.Id}/transfer", new TransferOrderRequest
        {
            WaiterId = waiterB.Id,
            RowVersion = o4.RowVersion,
        }, PosJson.Options);
        transferResp.StatusCode.Should().Be(HttpStatusCode.OK);

        var myAAfterTransfer = (await (await waiterA.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        var myBAfterTransfer = (await (await waiterBClient.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        myAAfterTransfer.Tables.Select(t => t.TableCode).Should().Equal("T01");
        myBAfterTransfer.Tables.Select(t => t.TableCode).Should().BeEquivalentTo("T02", "T04");

        // Request bill & settle T01: the settled party stays on the card until it is marked Departed (BD-29).
        (await waiterA.PostAsync($"/api/orders/{o1.Id}/serve", null)).EnsureSuccessStatusCode();
        var reqBill = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{o1.Id}/request-bill");
        reqBill.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var bill = (await (await waiterA.SendAsync(reqBill)).ReadEnvelopeAsync<BillDetailDto>()).Data!;

        var methods = (await (await cashier.GetAsync("/api/payment-methods")).ReadEnvelopeAsync<List<PaymentMethodDto>>()).Data!;
        var cashMethod = methods.First(m => m.IsCash);

        await cashier.PostAsJsonAsync($"/api/billing/{bill.Id}/claim", new ClaimBillRequest(), PosJson.Options);
        var claimed = (await (await cashier.GetAsync($"/api/billing/{bill.Id}")).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var finalized = (await (await cashier.PostAsJsonAsync($"/api/billing/{bill.Id}/finalize", new BillActionRequest { RowVersion = claimed.RowVersion }, PosJson.Options))
            .ReadEnvelopeAsync<BillDetailDto>()).Data!;
        await ApiScenario.PayAsync(cashier, finalized, cashMethod.Id);

        // BD-29 / BD-04b (wave 2): payment does not send the party home, so the settled table stays on the waiter's card until Departed.
        var myAAfterSettle = (await (await waiterA.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        var paidCard = myAAfterSettle.Tables.Should().ContainSingle(t => t.TableCode == "T01", "the party paid but still sits").Subject;
        paidCard.PrimaryOrderStatus.Should().Be(OrderStatus.Completed, "paid and the food was picked up");
        paidCard.HasBillRequested.Should().BeFalse("a settled bill is not a bill request");

        (await waiterA.PostAsync($"/api/orders/{o1.Id}/departed", null)).EnsureSuccessStatusCode();
        var myAAfterDeparted = (await (await waiterA.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        myAAfterDeparted.TableCount.Should().Be(0);
        myAAfterDeparted.Tables.Should().BeEmpty();
    }

    [Fact]
    public async Task OrderOverview_CalculatesServerTotalsWithoutDoubleCounting_MergedSplitPartialAndVoidBills()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var manager = await _factory.CreateTerminalClientAsync("manager1", ApiFactory.DemoPassword, "BILL-OV-MGR");

        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var item = menu.Items.First();
        var mods = menu.ModifierGroups
            .Where(g => item.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0)
            .Select(g => g.Options.First().Id)
            .ToList();

        var t03 = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == "T03");
        var t05 = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == "T05");
        var t06 = map.Sections.SelectMany(s => s.Tables).Single(t => t.Code == "T06");

        // Occupy T03 (primary) and merge T05 into T03 (companion).
        (await waiter.PostAsJsonAsync($"/api/tables/{t03.Id}/occupy", new OccupyTableRequest { GuestCount = 4, RowVersion = t03.RowVersion }, PosJson.Options)).EnsureSuccessStatusCode();
        (await waiter.PostAsJsonAsync($"/api/tables/{t03.Id}/merge", new MergeTablesRequest { CompanionTableId = t05.Id }, PosJson.Options)).EnsureSuccessStatusCode();

        // Served order with 2 seats on T03 -> split bill -> voided bill -> partial payment -> should NOT double count!
        var create = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = t03.Id,
                GuestCount = 4,
                Submit = true,
                Items = new[]
                {
                    new OrderItemInput { MenuItemId = item.Id, Quantity = 1, SeatCode = $"{t03.Code}A", ModifierOptionIds = mods },
                    new OrderItemInput { MenuItemId = item.Id, Quantity = 1, SeatCode = $"{t03.Code}B", ModifierOptionIds = mods },
                },
            }, options: PosJson.Options),
        };
        create.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var order3 = (await (await waiter.SendAsync(create)).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        foreach (var ticket in order3.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        }
        (await waiter.PostAsync($"/api/orders/{order3.Id}/serve", null)).EnsureSuccessStatusCode();

        // Request bill, then reopen it (marks first bill Voided and returns order to Served), then request a clean split bill so the voided bill does NOT count.
        var reqVoid = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order3.Id}/request-bill");
        reqVoid.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var firstBill = (await (await waiter.SendAsync(reqVoid)).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        await manager.PostAsJsonAsync($"/api/billing/{firstBill.Id}/claim", new ClaimBillRequest(), PosJson.Options);
        var claimedFirst = (await (await manager.GetAsync($"/api/billing/{firstBill.Id}")).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var reopenResp = await manager.PostAsJsonAsync($"/api/billing/{firstBill.Id}/reopen",
            new ReopenBillRequest { Reason = "Recreated for split", RowVersion = claimedFirst.RowVersion }, PosJson.Options);
        reopenResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Request fresh bill & split into 2 bills; finalize and pay part A partially.
        var reqSecond = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order3.Id}/request-bill");
        reqSecond.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var secondEnvelope = await (await waiter.SendAsync(reqSecond)).ReadEnvelopeAsync<BillDetailDto>();
        secondEnvelope.Success.Should().BeTrue(secondEnvelope.Message);
        var activeBill = secondEnvelope.Data!;
        await manager.PostAsJsonAsync($"/api/billing/{activeBill.Id}/claim", new ClaimBillRequest(), PosJson.Options);
        var activeClaimed = (await (await manager.GetAsync($"/api/billing/{activeBill.Id}")).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var splitA = (await (await manager.PostAsJsonAsync($"/api/billing/{activeBill.Id}/split", new SplitBillRequest
        {
            RowVersion = activeClaimed.RowVersion,
            Parts = new[] { new SplitBillPart { BillItemIds = new[] { activeClaimed.Items[1].Id } } },
        }, PosJson.Options)).ReadEnvelopeAsync<BillDetailDto>()).Data!;

        var splitB = (await (await manager.GetAsync($"/api/billing/{splitA.SiblingBillIds.Single(id => id != splitA.Id)}")).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        await manager.PostAsJsonAsync($"/api/billing/{splitA.Id}/claim", new ClaimBillRequest(), PosJson.Options);
        var splitAClaimed = (await (await manager.GetAsync($"/api/billing/{splitA.Id}")).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var splitAFin = (await (await manager.PostAsJsonAsync($"/api/billing/{splitA.Id}/finalize", new BillActionRequest { RowVersion = splitAClaimed.RowVersion }, PosJson.Options))
            .ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var methods = (await (await manager.GetAsync("/api/payment-methods")).ReadEnvelopeAsync<List<PaymentMethodDto>>()).Data!;
        var cashMethod = methods.First(m => m.IsCash);
        var partialPay = decimal.Round(splitAFin.GrandTotal / 2m, 2, MidpointRounding.AwayFromZero);
        var payReq = new HttpRequestMessage(HttpMethod.Post, $"/api/billing/{splitAFin.Id}/payments")
        {
            Content = JsonContent.Create(new AddPaymentRequest
            {
                PaymentMethodId = cashMethod.Id,
                Amount = partialPay,
                Tendered = partialPay,
                RowVersion = splitAFin.RowVersion,
            }, options: PosJson.Options),
        };
        payReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        (await manager.SendAsync(payReq)).EnsureSuccessStatusCode();

        // Also open an unbilled parcel order on T06.
        var parcelOrder = await CreateOrderAsync(waiter, t06.Id, item.Id, mods, guests: 1, isParcel: true);

        // Select BOTH merged tables (T03 + T05) + T06 and an available table (e.g. T08) on the server overview endpoint.
        var t08 = map.Sections.SelectMany(s => s.Tables).First(t => t.Status == TableStatus.Available && t.Id != t03.Id && t.Id != t05.Id && t.Id != t06.Id);
        var overviewResp = await adminOrManager(manager).GetAsync(
            $"/api/tables/overview?selectedTableIds={t03.Id}&selectedTableIds={t05.Id}&selectedTableIds={t06.Id}&selectedTableIds={t08.Id}");
        overviewResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var overview = (await overviewResp.ReadEnvelopeAsync<TableOrderOverviewDto>()).Data!;

        var row3 = overview.Tables.Single(r => r.TableId == t03.Id);
        var row5 = overview.Tables.Single(r => r.TableId == t05.Id);
        var row6 = overview.Tables.Single(r => r.TableId == t06.Id);
        var row8 = overview.Tables.Single(r => r.TableId == t08.Id);

        row5.IsMergedCompanion.Should().BeTrue();
        row5.TotalOrderValue.Should().Be(0m, "merged companion must not double-count primary party's order");
        row5.GuestCount.Should().Be(0);
        row8.TotalOrderValue.Should().Be(0m, $"available tables carry zero order value (table {t08.Code})");

        var expectedBilledTotal = splitAFin.GrandTotal + splitB.GrandTotal;
        row3.BilledTotalValue.Should().Be(expectedBilledTotal, "voided bill excluded, split bills summed without double count");
        row3.EstimatedUnbilledValue.Should().Be(0m);
        row3.PaidAmount.Should().Be(partialPay);
        row3.OutstandingAmount.Should().Be(expectedBilledTotal - partialPay);

        row6.BilledTotalValue.Should().Be(0m);
        row6.EstimatedUnbilledValue.Should().Be(parcelOrder.ApproxSubtotal);
        row6.ParcelCharges.Should().Be(parcelOrder.Items.Sum(i => i.PackagingPerLine ? i.PackagingCharge : i.PackagingCharge * i.Quantity));

        overview.Summary.SelectedTableCount.Should().Be(4);
        overview.Summary.ActiveTableCount.Should().Be(2, "T03 primary party and T06 are active; T05 companion and T08 available are excluded");
        overview.Summary.GuestCount.Should().Be(5, "T03 party 4 + T06 1");
        overview.Summary.ActiveOrderCount.Should().Be(2);
        overview.Summary.BilledTotalValue.Should().Be(expectedBilledTotal);
        overview.Summary.EstimatedUnbilledValue.Should().Be(parcelOrder.ApproxSubtotal);
        overview.Summary.TotalOrderValue.Should().Be(expectedBilledTotal + parcelOrder.ApproxSubtotal);
        overview.Summary.PaidAmount.Should().Be(partialPay);
        overview.Summary.OutstandingAmount.Should().Be((expectedBilledTotal - partialPay) + parcelOrder.ApproxSubtotal);
    }

    private static HttpClient adminOrManager(HttpClient client) => client;

    private static async Task<OrderDetailDto> CreateOrderAsync(
        HttpClient waiter,
        int tableId,
        int menuItemId,
        List<int> modifiers,
        int guests,
        bool isParcel = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = tableId,
                GuestCount = guests,
                Submit = true,
                Items = new[]
                {
                    new OrderItemInput
                    {
                        MenuItemId = menuItemId,
                        Quantity = 1,
                        IsParcel = isParcel,
                        ModifierOptionIds = modifiers,
                    },
                },
            }, options: PosJson.Options),
        };
        req.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var resp = await waiter.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        return (await resp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
    }
}
