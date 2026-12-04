using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using HotelPOS.Api.Common;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reports;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Api.Tests;

// Final gap closure (billing agent): a payment succeeds and the receipt printer then fails. Whatever the cashier or the terminal does
// next (press PAY again, resend after a lost answer, reprint) must never take the money twice, and must leave the shift's drawer figure alone.
public sealed class PaymentRetryAndReceiptApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public PaymentRetryAndReceiptApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task APaymentWhoseReceiptDidNotPrint_IsNeverTakenTwice_ByAReplay_ALostAnswer_OrAFreshKey_AndCashAboveTheBalanceNeedsTendered()
    {
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var cashierLogin = await _factory.LoginAsync("cashier1", ApiFactory.DemoPassword, "BILL-R" + Guid.NewGuid().ToString("N")[..4]);
        using var cashier = _factory.CreateClient();
        cashier.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cashierLogin.AccessToken);

        var denominations = (await (await cashier.GetAsync("/api/denominations")).ReadEnvelopeAsync<IReadOnlyList<DenominationDto>>()).Data!;
        var shift = (await (await cashier.PostAsJsonAsync("/api/shifts", new OpenShiftRequest
        {
            Counts = new[] { new DenominationCountDto { DenominationId = denominations.First(d => d.Value == 500m).Id, Quantity = 1 } },
        }, PosJson.Options)).ReadEnvelopeAsync<CashShiftDto>()).Data!;

        var bill = await RequestBillAsync(waiter, kitchen);
        bill = (await (await cashier.PostAsJsonAsync($"/api/billing/{bill.Id}/claim", new ClaimBillRequest(), PosJson.Options)).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var cashId = (await (await cashier.GetAsync("/api/payment-methods")).ReadEnvelopeAsync<IReadOnlyList<PaymentMethodDto>>()).Data!
            .First(m => m.Code == PaymentMethodCodes.Cash).Id;

        // Cash above the balance with no tendered figure is refused; nothing is taken.
        var silent = await PostPaymentAsync(cashier, bill.Id, new AddPaymentRequest { PaymentMethodId = cashId, Amount = bill.GrandTotal + 5000m, RowVersion = bill.RowVersion }, Guid.NewGuid());
        silent.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GetBillAsync(cashier, bill.Id)).Payments.Should().BeEmpty();

        // The real payment: 50 more tendered than the total, so there is change.
        var key = Guid.NewGuid();
        var request = new AddPaymentRequest { PaymentMethodId = cashId, Amount = bill.GrandTotal, Tendered = bill.GrandTotal + 50m, RowVersion = bill.RowVersion };
        var first = await PostPaymentAsync(cashier, bill.Id, request, key);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var paid = (await first.ReadEnvelopeAsync<BillDetailDto>()).Data!;
        paid.Status.Should().Be(BillStatus.Settled);
        var payment = paid.Payments.Single();
        payment.ChangeAmount.Should().Be(50m);

        // The printer fails: the terminal reports it. Only the flag moves.
        var failed = await cashier.PostAsJsonAsync($"/api/billing/payments/{payment.Id}/receipt-print", new RecordReceiptPrintRequest { Status = ReceiptPrintStatus.Failed }, PosJson.Options);
        failed.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterFail = (await failed.ReadEnvelopeAsync<BillDetailDto>()).Data!;
        afterFail.Payments.Single().ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.Failed);
        (afterFail.Status, afterFail.PaidAmount, afterFail.BalanceDue).Should().Be((BillStatus.Settled, paid.GrandTotal, 0m));

        // 1. The cashier presses PAY again with the same key: the stored answer comes back, no second payment.
        var replay = await PostPaymentAsync(cashier, bill.Id, request, key);
        replay.StatusCode.Should().Be(HttpStatusCode.OK);
        replay.Headers.Contains(IdempotencyMiddleware.ReplayedHeader).Should().BeTrue();

        // 2. The stored answer is gone (restart, 48 h): the payment row itself still stops a second charge.
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().IdempotencyRecords.Where(r => r.Key == key).ExecuteDeleteAsync();
        }

        var recovered = await PostPaymentAsync(cashier, bill.Id, request, key);
        recovered.StatusCode.Should().Be(HttpStatusCode.OK);
        (await recovered.ReadEnvelopeAsync<BillDetailDto>()).Data!.Payments.Should().ContainSingle();

        // 3. The same key with a different amount is a different request.
        var mismatch = await PostPaymentAsync(cashier, bill.Id, request with { Amount = 1m, Tendered = 1m }, key);
        mismatch.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 4. A fresh key on the settled bill is refused: nothing left to pay.
        var current = await GetBillAsync(cashier, bill.Id);
        var fresh = await PostPaymentAsync(cashier, bill.Id, request with { RowVersion = current.RowVersion }, Guid.NewGuid());
        fresh.StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await GetBillAsync(cashier, bill.Id)).Payments.Should().ContainSingle("one sale, one payment row");

        // The reprint works: the flag clears and a late "failed" never takes it back.
        var printed = await cashier.PostAsJsonAsync($"/api/billing/payments/{payment.Id}/receipt-print", new RecordReceiptPrintRequest { Status = ReceiptPrintStatus.Printed }, PosJson.Options);
        (await printed.ReadEnvelopeAsync<BillDetailDto>()).Data!.Payments.Single().ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.Printed);
        var late = await cashier.PostAsJsonAsync($"/api/billing/payments/{payment.Id}/receipt-print", new RecordReceiptPrintRequest { Status = ReceiptPrintStatus.Failed }, PosJson.Options);
        (await late.ReadEnvelopeAsync<BillDetailDto>()).Data!.Payments.Single().ReceiptPrintStatus.Should().Be(ReceiptPrintStatus.Printed);

        // The drawer holds the float and the sale once; the change is not in it.
        var x = (await (await cashier.GetAsync($"/api/shifts/{shift.Id}/x-report")).ReadEnvelopeAsync<ShiftReportDto>()).Data!;
        x.ExpectedCash.Should().Be(500m + paid.GrandTotal);
        x.Shift.CashCollections.Should().Be(paid.GrandTotal);
    }

    private static async Task<HttpResponseMessage> PostPaymentAsync(HttpClient client, int billId, AddPaymentRequest request, Guid key)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/billing/{billId}/payments") { Content = JsonContent.Create(request, options: PosJson.Options) };
        message.Headers.Add(PosHeaders.IdempotencyKey, key.ToString());
        return await client.SendAsync(message);
    }

    private static async Task<BillDetailDto> GetBillAsync(HttpClient client, int billId) =>
        (await (await client.GetAsync($"/api/billing/{billId}")).ReadEnvelopeAsync<BillDetailDto>()).Data!;

    private static async Task<BillDetailDto> RequestBillAsync(HttpClient waiter, HttpClient kitchen)
    {
        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).First(t => t.Status == TableStatus.Available);
        var entry = menu.Items.First(i => i.IsAvailable);
        using var create = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = table.Id,
                GuestCount = 2,
                Submit = true,
                Items = new[]
                {
                    new OrderItemInput
                    {
                        MenuItemId = entry.Id,
                        PortionId = entry.Portions.FirstOrDefault()?.Id,
                        Quantity = 2,
                        ModifierOptionIds = menu.ModifierGroups
                            .Where(g => entry.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0)
                            .Select(g => g.Options.First().Id)
                            .ToList(),
                    },
                },
            }, options: PosJson.Options),
        };
        create.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var order = (await (await waiter.SendAsync(create)).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        foreach (var ticket in order.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
            (await waiter.PostAsync($"/api/kitchen/orders/{ticket.Id}/pickup", null)).EnsureSuccessStatusCode();
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        request.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        return (await (await waiter.SendAsync(request)).ReadEnvelopeAsync<BillDetailDto>()).Data!;
    }
}
