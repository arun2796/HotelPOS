using System.Net;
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
using Xunit;

namespace HotelPOS.Api.Tests;

// Scenarios F & G (HPOS-F006): Mixed Cash/UPI/Card payments, method-specific refunds, shift reconciliation, X/Z report, Day End & Payments report.
public sealed class ShiftReconciliationApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public ShiftReconciliationApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ScenariosFG_MixedPaymentsAndMethodRefunds_ReconcileShiftDrawerUpiCard_AndExcludeNonCashFromExpectedCash()
    {
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        using var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        var terminalCode = "BILL-F" + Guid.NewGuid().ToString("N")[..4];
        var cashierLogin = await _factory.LoginAsync("cashier1", ApiFactory.DemoPassword, terminalCode);
        using var cashier = _factory.CreateClient();
        cashier.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", cashierLogin.AccessToken);

        // 1. Open shift with 500.00 float.
        var denoms = (await (await cashier.GetAsync("/api/denominations")).ReadEnvelopeAsync<IReadOnlyList<DenominationDto>>()).Data!;
        var note500 = denoms.First(d => d.Value == 500m);
        var openRes = await cashier.PostAsJsonAsync("/api/shifts", new OpenShiftRequest
        {
            Counts = new[] { new DenominationCountDto { DenominationId = note500.Id, Quantity = 1 } },
        }, PosJson.Options);
        openRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var shift = (await openRes.ReadEnvelopeAsync<CashShiftDto>()).Data!;

        // 2. Create order -> serve -> request bill.
        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).First(t => t.Status == TableStatus.Available);
        var entry = menu.Items.First(i => i.IsAvailable);

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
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
                        Quantity = 3,
                        ModifierOptionIds = menu.ModifierGroups
                            .Where(g => entry.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0)
                            .Select(g => g.Options.First().Id)
                            .ToList(),
                    },
                },
            }, options: PosJson.Options),
        };
        createReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var order = (await (await waiter.SendAsync(createReq)).ReadEnvelopeAsync<OrderDetailDto>()).Data!;

        foreach (var ticket in order.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
            (await waiter.PostAsync($"/api/kitchen/orders/{ticket.Id}/pickup", null)).EnsureSuccessStatusCode();
        }

        using var billReq = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        billReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var bill = (await (await waiter.SendAsync(billReq)).ReadEnvelopeAsync<BillDetailDto>()).Data!;

        // Claim bill and split into exact Cash + UPI + Card mixed payments (Scenario F).
        bill = (await (await cashier.PostAsJsonAsync($"/api/billing/{bill.Id}/claim", new ClaimBillRequest(), PosJson.Options)).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var methods = (await (await cashier.GetAsync("/api/payment-methods")).ReadEnvelopeAsync<IReadOnlyList<PaymentMethodDto>>()).Data!;
        var cashMethod = methods.First(m => m.Code == PaymentMethodCodes.Cash);
        var upiMethod = methods.First(m => m.Code == PaymentMethodCodes.Upi);
        var cardMethod = methods.First(m => m.Code == PaymentMethodCodes.Card);

        var cashPart = Math.Round(bill.GrandTotal * 0.40m, 2);
        var upiPart = Math.Round(bill.GrandTotal * 0.35m, 2);
        var cardPart = bill.GrandTotal - cashPart - upiPart;

        bill = await PayAsync(cashier, bill.Id, cashMethod.Id, cashPart, bill.RowVersion, null);
        bill.PaidAmount.Should().Be(cashPart);
        bill.BalanceDue.Should().Be(bill.GrandTotal - cashPart);

        bill = await PayAsync(cashier, bill.Id, upiMethod.Id, upiPart, bill.RowVersion, "UPI-REF-001");
        bill = await PayAsync(cashier, bill.Id, cardMethod.Id, cardPart, bill.RowVersion, "CARD-AUTH-002");
        bill.Status.Should().Be(BillStatus.Settled);
        bill.BalanceDue.Should().Be(0m);

        // Verify X report & shift before refund: ExpectedCash = Float + Cash ONLY (no UPI/Card!).
        var xReport = (await (await cashier.GetAsync($"/api/shifts/{shift.Id}/x-report")).ReadEnvelopeAsync<ShiftReportDto>()).Data!;
        xReport.ExpectedCash.Should().Be(500m + cashPart);
        xReport.Shift.CashCollections.Should().Be(cashPart);
        xReport.Shift.UpiCollections.Should().Be(upiPart);
        xReport.Shift.CardCollections.Should().Be(cardPart);
        xReport.TotalCollections.Should().Be(bill.GrandTotal);

        // 3. Process an authorized partial UPI refund (Scenario G) -> reduces UPI net only, NOT physical cash!
        var upiPayment = bill.Payments.First(p => p.MethodCode == PaymentMethodCodes.Upi);
        var refundAmount = Math.Min(10m, upiPayment.Amount);
        using var refundReq = new HttpRequestMessage(HttpMethod.Post, $"/api/billing/{bill.Id}/refunds")
        {
            Content = JsonContent.Create(new RefundRequest
            {
                PaymentId = upiPayment.Id,
                Amount = refundAmount,
                Reason = "Customer UPI adjustment",
                Approval = new ManagerApprovalDto { ApproverUsername = "manager1", ApproverPassword = ApiFactory.DemoPassword },
                RowVersion = bill.RowVersion,
            }, options: PosJson.Options),
        };
        refundReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var refundRes = await cashier.SendAsync(refundReq);
        refundRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. Verify shift & X report after UPI refund: ExpectedCash unchanged; UPI net reduced by refundAmount.
        var afterRefundReport = (await (await cashier.GetAsync($"/api/shifts/{shift.Id}/x-report")).ReadEnvelopeAsync<ShiftReportDto>()).Data!;
        afterRefundReport.ExpectedCash.Should().Be(500m + cashPart, "UPI refund must not alter physical cash drawer expected balance");
        afterRefundReport.Shift.UpiCollections.Should().Be(upiPart);
        afterRefundReport.Shift.UpiRefunds.Should().Be(refundAmount);
        afterRefundReport.Shift.NetUpi.Should().Be(upiPart - refundAmount);
        afterRefundReport.Shift.NetCard.Should().Be(cardPart);

        // 5. Close shift with reconciled UPI & Card amounts -> Z report records variances accurately.
        var currentShift = (await (await cashier.GetAsync("/api/shifts/current")).ReadEnvelopeAsync<CashShiftDto>()).Data!;
        var closeRes = await cashier.PostAsJsonAsync($"/api/shifts/{shift.Id}/close", new CloseShiftRequest
        {
            Counts = new[] { new DenominationCountDto { DenominationId = note500.Id, Quantity = 1 } },
            VarianceReason = "Test close",
            UpiReconciledAmount = upiPart - refundAmount,
            CardReconciledAmount = cardPart - 5m,
            RowVersion = currentShift.RowVersion,
        }, PosJson.Options);
        closeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var zReport = (await closeRes.ReadEnvelopeAsync<ShiftReportDto>()).Data!;
        zReport.IsFinal.Should().BeTrue();
        zReport.UpiVariance.Should().Be(0m);
        zReport.CardVariance.Should().Be(-5m);
    }

    private static async Task<BillDetailDto> PayAsync(HttpClient client, int billId, int methodId, decimal amount, string rowVersion, string? reference)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/billing/{billId}/payments")
        {
            Content = JsonContent.Create(new AddPaymentRequest
            {
                PaymentMethodId = methodId,
                Amount = amount,
                Tendered = reference is null ? amount : null,
                Reference = reference,
                RowVersion = rowVersion,
            }, options: PosJson.Options),
        };
        req.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var res = await client.SendAsync(req);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await res.ReadEnvelopeAsync<BillDetailDto>()).Data!;
    }
}
