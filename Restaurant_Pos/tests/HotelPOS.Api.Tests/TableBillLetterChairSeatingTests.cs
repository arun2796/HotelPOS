using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Print;

namespace HotelPOS.Api.Tests;

public class TableBillLetterChairSeatingTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public TableBillLetterChairSeatingTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BillLetter_LockChairs_LeavesRemainingLettersAndChairsAvailable_And_IndependentAcrossTables()
    {
        var waiter1 = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var cashier = await _factory.CreateAuthenticatedClientAsync("cashier1", ApiFactory.DemoPassword);

        var t01 = await FindTableAsync(waiter1, "01");
        var t02 = await FindTableAsync(waiter1, "02");

        // 1. Waiter 1 locks chairs 1, 2 to Bill A on Table 01 (6 chairs -> A..F)
        var lockAResp = await PostJsonAsync(waiter1, $"/api/tables/{t01.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "A",
            ChairNumbers = new[] { 1, 2 },
            GuestCount = 2,
            Submit = false,
        }, Guid.NewGuid());
        lockAResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var orderA = (await lockAResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        orderA.BillLetter.Should().Be("A");
        orderA.ChairNumbers.Should().Equal(1, 2);
        orderA.GuestCount.Should().Be(2);

        // Available bills for Table 01: B..F; chairs 3..6 are Free
        var t01AfterA = await GetTableAsync(waiter1, t01.Id);
        t01AfterA.AvailableBillLetters.Should().Equal("B", "C", "D", "E", "F");
        t01AfterA.Chairs.Where(c => c.Number is 1 or 2).Should().OnlyContain(c => c.Status == ChairStatus.Occupied && c.BillLetter == "A");
        t01AfterA.Chairs.Where(c => c.Number >= 3).Should().OnlyContain(c => c.Status == ChairStatus.Free);

        // 2. Chairs locked to A cannot be locked to B
        var conflictChairResp = await PostJsonAsync(waiter1, $"/api/tables/{t01.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "B",
            ChairNumbers = new[] { 2, 3 },
            GuestCount = 2,
            Submit = false,
        }, Guid.NewGuid());
        conflictChairResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var conflictBody = await conflictChairResp.ReadEnvelopeAsync<object>();
        conflictBody.Errors.Should().Contain(e => e.Code == "CHAIR_CONFLICT" && e.Message.Contains("C2"), "the loser is told which chair went (FLR-022)");

        // 3. Table 02 (5 chairs -> A..E) is completely independent: Bill A + chairs 1, 2 can be locked on Table 02
        var lockT02Resp = await PostJsonAsync(waiter1, $"/api/tables/{t02.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "A",
            ChairNumbers = new[] { 1, 2 },
            GuestCount = 2,
            Submit = false,
        }, Guid.NewGuid());
        lockT02Resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var t02After = await GetTableAsync(waiter1, t02.Id);
        t02After.BillLetters.Select(b => b.Letter).Should().Equal("A", "B", "C", "D", "E");
        t02After.AvailableBillLetters.Should().Equal("B", "C", "D", "E");

        // Cleanup: cancel both draft orders so other tests have clean tables
        await CancelOrderAsync(waiter1, orderA.Id);
        var orderT02 = (await lockT02Resp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        await CancelOrderAsync(waiter1, orderT02.Id);
    }

    [Fact]
    public async Task SecondWaiter_SeesLockedChairsAndLetter_WithNoOrderDetails_WhileCashierCanOpen()
    {
        var waiter1 = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var waiter2 = await _factory.CreateAuthenticatedClientAsync("waiter2", ApiFactory.DemoPassword);
        var cashier = await _factory.CreateAuthenticatedClientAsync("cashier1", ApiFactory.DemoPassword);

        var t01 = await FindTableAsync(waiter1, "01");
        var menu = await MenuAsync(waiter1);
        var naan = menu.Items.First(i => i.Name == "Butter Naan");

        var lockResp = await PostJsonAsync(waiter1, $"/api/tables/{t01.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "A",
            ChairNumbers = new[] { 1, 2 },
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 2 } },
            Submit = true,
        }, Guid.NewGuid());
        lockResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var orderA = (await lockResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;

        // Waiter 2 sees Bill A and Chairs 1, 2 as Locked with NO order details
        var t01ForW2 = await GetTableAsync(waiter2, t01.Id);
        var billAForW2 = t01ForW2.BillLetters.Single(b => b.Letter == "A");
        billAForW2.State.Should().Be(BillLetterState.Locked);
        billAForW2.OrderId.Should().BeNull();
        billAForW2.OrderNumber.Should().BeNull();
        billAForW2.WaiterName.Should().BeNull();
        foreach (var ch in t01ForW2.Chairs.Where(c => c.Number is 1 or 2))
        {
            ch.Status.Should().Be(ChairStatus.Occupied);
            ch.ActiveOrderId.Should().BeNull();
            ch.ActiveOrderNumber.Should().BeNull();
            ch.WaiterName.Should().BeNull();
        }

        // Waiter 2 cannot open Waiter 1's order
        var forbiddenResp = await waiter2.GetAsync($"/api/orders/{orderA.Id}");
        forbiddenResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Cashier CAN see and open Waiter 1's order
        var t01ForCashier = await GetTableAsync(cashier, t01.Id);
        var billAForCashier = t01ForCashier.BillLetters.Single(b => b.Letter == "A");
        billAForCashier.OrderId.Should().Be(orderA.Id);
        billAForCashier.OrderNumber.Should().Be(orderA.OrderNumber);
        var cashierOrderResp = await cashier.GetAsync($"/api/orders/{orderA.Id}");
        cashierOrderResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Cleanup via manager/cashier cancel
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        await CancelOrderAsync(manager, orderA.Id);
    }

    [Fact]
    public async Task SimultaneousLock_And_PayReleasesOnlyThatBillChairsAndLetter_WithBillMetadataAndTotalsPreserved()
    {
        var waiter1 = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        var waiter2 = await _factory.CreateAuthenticatedClientAsync("waiter2", ApiFactory.DemoPassword);
        // Phase 10: a UPI payment needs the cashier's open shift on a terminal (SHIFT_REQUIRED, BD-29); the helper opens one.
        var cashier = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILLING-01");
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);

        var t01 = await FindTableAsync(waiter1, "01");
        var menu = await MenuAsync(waiter1);
        var naan = menu.Items.First(i => i.Name == "Butter Naan");

        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);

        // Concurrent lock on Chair 3 & Bill B: only one succeeds
        var t1 = PostJsonAsync(waiter1, $"/api/tables/{t01.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "B",
            ChairNumbers = new[] { 3, 4 },
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 2 } },
            Submit = true,
        }, Guid.NewGuid());
        var t2 = PostJsonAsync(waiter2, $"/api/tables/{t01.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "B",
            ChairNumbers = new[] { 3, 4 },
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        var results = await Task.WhenAll(t1, t2);
        results.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);
        results.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1);

        var winnerResp = results.Single(r => r.StatusCode == HttpStatusCode.Created);
        var orderB = (await winnerResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;

        try
        {
            // Also lock Bill C on chairs 5, 6
            var orderCResp = await PostJsonAsync(waiter1, $"/api/tables/{t01.Id}/orders", new CreateTableOrderRequest
            {
                BillLetter = "C",
                ChairNumbers = new[] { 5, 6 },
                GuestCount = 2,
                Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
                Submit = true,
            }, Guid.NewGuid());
            orderCResp.StatusCode.Should().Be(HttpStatusCode.Created);
            var orderC = (await orderCResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;

            try
            {
                // Serve & request bill for B and verify Bill shows Table, BillLetter, Chairs, and exact totals
                foreach (var ticket in orderB.Tickets)
                {
                    (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
                    (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
                }
                (await manager.PostAsync($"/api/orders/{orderB.Id}/serve", null)).EnsureSuccessStatusCode();

                var billResp = await PostJsonAsync(cashier, $"/api/orders/{orderB.Id}/bill", new { }, Guid.NewGuid());
                billResp.StatusCode.Should().Be(HttpStatusCode.OK);
                var bill = (await billResp.ReadEnvelopeAsync<BillDetailDto>()).Data!;
                bill.TableCode.Should().Be("01");
                bill.BillLetter.Should().Be("B");
                bill.ChairNumbers.Should().Equal(3, 4);
                bill.GuestCount.Should().Be(2);
                bill.ShowChairColumn.Should().BeFalse();
                bill.GrandTotal.Should().Be(Math.Round(bill.TaxableAmount + bill.TaxAmount, 0, MidpointRounding.AwayFromZero));

                // Pay Bill B (UPI method 3) -> frees letter B and leaves chairs 3, 4 paid-seated (BD-01); C (chairs 5, 6) stays locked!
                var payResp = await PostJsonAsync(cashier, $"/api/billing/{bill.Id}/payments", new AddPaymentRequest
                {
                    PaymentMethodId = 3,
                    Amount = bill.GrandTotal,
                    Reference = "UPI-F008-TEST",
                    RowVersion = bill.RowVersion,
                }, Guid.NewGuid());
                payResp.StatusCode.Should().Be(HttpStatusCode.OK);

                var t01AfterPay = await GetTableAsync(cashier, t01.Id);
                t01AfterPay.BillLetters.Single(b => b.Letter == "B").State.Should().Be(BillLetterState.Free);
                t01AfterPay.BillLetters.Single(b => b.Letter == "C").State.Should().Be(BillLetterState.Locked);
                t01AfterPay.Chairs.Where(c => c.Number is 3 or 4).Should().OnlyContain(c => c.Status == ChairStatus.PaidSeated);
                t01AfterPay.Chairs.Where(c => c.Number is 5 or 6).Should().OnlyContain(c => c.Status == ChairStatus.Occupied);

                // The paid group leaves: its chairs free again, and the shared demo table is left as it was found.
                (await manager.PostAsync($"/api/orders/{orderB.Id}/departed", null)).EnsureSuccessStatusCode();
                (await GetTableAsync(cashier, t01.Id)).Chairs.Where(c => c.Number is 3 or 4).Should().OnlyContain(c => c.Status == ChairStatus.Free);
            }
            finally
            {
                await CancelOrderAsync(manager, orderC.Id);
            }
        }
        finally
        {
            // Ensure B is cancelled if payment didn't complete
            var checkB = await manager.GetAsync($"/api/orders/{orderB.Id}");
            if (checkB.IsSuccessStatusCode)
            {
                var curB = (await checkB.ReadEnvelopeAsync<OrderDetailDto>()).Data;
                if (curB is not null && curB.Status is not (OrderStatus.Paid or OrderStatus.Completed or OrderStatus.Cancelled))
                {
                    await CancelOrderAsync(manager, orderB.Id);
                }
            }
        }
    }

    private async Task<TableDto> FindTableAsync(HttpClient client, string code)
    {
        var map = (await (await client.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        return map.Sections.SelectMany(s => s.Tables).First(t => t.Code == code);
    }

    private async Task<TableDto> GetTableAsync(HttpClient client, int tableId)
    {
        var detail = (await (await client.GetAsync($"/api/tables/{tableId}")).ReadEnvelopeAsync<TableDetailDto>()).Data!;
        return detail.Table;
    }

    private async Task<MenuDto> MenuAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;

    private async Task CancelOrderAsync(HttpClient client, int orderId)
    {
        var resp = await PostJsonAsync(client, $"/api/orders/{orderId}/cancel", new CancelOrderRequest
        {
            Reason = "Test cleanup",
        }, Guid.NewGuid());
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static Task<HttpResponseMessage> PostJsonAsync<T>(HttpClient client, string url, T body, Guid key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Idempotency-Key", key.ToString());
        return client.SendAsync(req);
    }
}
