using System.Globalization;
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
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reports;
using HotelPOS.Infrastructure.Services;
using Xunit;

namespace HotelPOS.Api.Tests;

// Scenario H: End-to-end full business day flow across all implemented features (HPOS-F001..F006 & HPOS-005).
[Collection(BackupCollection.Name)]
public sealed class FullBusinessDayScenarioTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public FullBusinessDayScenarioTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ScenarioH_FullBusinessDay_OrderKitchenPickupPreBillMixedPayShiftCloseAndReports()
    {
        using var admin = await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        using var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);

        var terminalCode = "BILL-H" + Guid.NewGuid().ToString("N")[..4];
        var cashierLogin = await _factory.LoginAsync("cashier1", ApiFactory.DemoPassword, terminalCode);
        using var cashier = _factory.CreateClient();
        cashier.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cashierLogin.AccessToken);

        // 1. Open shift with 500.00 float.
        var denoms = (await (await cashier.GetAsync("/api/denominations")).ReadEnvelopeAsync<IReadOnlyList<DenominationDto>>()).Data!;
        var note500 = denoms.First(d => d.Value == 500m);
        var openRes = await cashier.PostAsJsonAsync("/api/shifts", new OpenShiftRequest
        {
            Counts = new[] { new DenominationCountDto { DenominationId = note500.Id, Quantity = 1 } },
        }, PosJson.Options);
        openRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var shift = (await openRes.ReadEnvelopeAsync<CashShiftDto>()).Data!;

        // 2. Waiter takes order -> appears in Waiter's My Tables (HPOS-F001).
        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).First(t => t.Status == TableStatus.Available);
        var entry = menu.Items.First(i => i.IsAvailable);

        using var orderReq = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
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
        orderReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var order = (await (await waiter.SendAsync(orderReq)).ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        order.Tickets.Should().NotBeEmpty();

        var myTables = (await (await waiter.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        myTables.Tables.Should().Contain(t => t.TableId == table.Id);

        // 3. Admin can monitor kitchen (200) but cannot mutate tickets (403) (HPOS-F002).
        (await admin.GetAsync("/api/kitchen/orders")).StatusCode.Should().Be(HttpStatusCode.OK);
        var firstTicket = order.Tickets.First();
        (await admin.PostAsync($"/api/kitchen/orders/{firstTicket.Id}/start", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 4. Kitchen accepts (start -> Preparing) and marks ready; Waiter confirms pickup (HPOS-F004).
        foreach (var ticket in order.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
            (await waiter.PostAsync($"/api/kitchen/orders/{ticket.Id}/pickup", null)).EnsureSuccessStatusCode();
        }

        // 5. Waiter requests pre-payment bill + idempotent retry returns identical bill (HPOS-005 & HPOS-F005).
        var billKey = Guid.NewGuid().ToString();
        using var billReq1 = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        billReq1.Headers.Add(PosHeaders.IdempotencyKey, billKey);
        var bill1 = (await (await waiter.SendAsync(billReq1)).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        bill1.InvoiceNumber.Should().BeNull("tax invoice number is issued only on settlement");

        using var billReq2 = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        billReq2.Headers.Add(PosHeaders.IdempotencyKey, billKey);
        var bill2 = (await (await waiter.SendAsync(billReq2)).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        bill2.Id.Should().Be(bill1.Id);
        bill2.BillNumber.Should().Be(bill1.BillNumber);

        // 6. Cashier claims & settles bill with mixed Cash + UPI + Card payments (HPOS-F006).
        var bill = (await (await cashier.PostAsJsonAsync($"/api/billing/{bill1.Id}/claim", new ClaimBillRequest(), PosJson.Options)).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        var methods = (await (await cashier.GetAsync("/api/payment-methods")).ReadEnvelopeAsync<IReadOnlyList<PaymentMethodDto>>()).Data!;
        var cashMethod = methods.First(m => m.Code == PaymentMethodCodes.Cash);
        var upiMethod = methods.First(m => m.Code == PaymentMethodCodes.Upi);
        var cardMethod = methods.First(m => m.Code == PaymentMethodCodes.Card);

        var cashPart = Math.Round(bill.GrandTotal * 0.40m, 2);
        var upiPart = Math.Round(bill.GrandTotal * 0.30m, 2);
        var cardPart = bill.GrandTotal - cashPart - upiPart;

        bill = await PayAsync(cashier, bill.Id, cashMethod.Id, cashPart, bill.RowVersion, null);
        bill = await PayAsync(cashier, bill.Id, upiMethod.Id, upiPart, bill.RowVersion, "UPI-H-001");
        bill = await PayAsync(cashier, bill.Id, cardMethod.Id, cardPart, bill.RowVersion, "CARD-H-002");
        bill.Status.Should().Be(BillStatus.Settled);
        bill.InvoiceNumber.Should().NotBeNullOrWhiteSpace();

        // BD-29: the settled table stays on the waiter's My Tables (paid, still seated) until the party is marked Departed.
        var myTablesAfter = (await (await waiter.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        myTablesAfter.Tables.Should().ContainSingle(t => t.TableId == table.Id).Which.PrimaryOrderStatus.Should().Be(OrderStatus.Completed, "paid and the food was picked up");

        (await waiter.PostAsync($"/api/orders/{order.Id}/departed", null)).EnsureSuccessStatusCode();
        var myTablesDeparted = (await (await waiter.GetAsync("/api/tables/my")).ReadEnvelopeAsync<WaiterTablesOverviewDto>()).Data!;
        myTablesDeparted.Tables.Should().NotContain(t => t.TableId == table.Id);

        // 7. Shift X-report & Close with UPI/Card reconciliation.
        var xReport = (await (await cashier.GetAsync($"/api/shifts/{shift.Id}/x-report")).ReadEnvelopeAsync<ShiftReportDto>()).Data!;
        xReport.ExpectedCash.Should().Be(500m + cashPart);
        xReport.Shift.UpiCollections.Should().Be(upiPart);
        xReport.Shift.CardCollections.Should().Be(cardPart);

        var currentShift = (await (await cashier.GetAsync("/api/shifts/current")).ReadEnvelopeAsync<CashShiftDto>()).Data!;
        var closeRes = await cashier.PostAsJsonAsync($"/api/shifts/{shift.Id}/close", new CloseShiftRequest
        {
            Counts = new[] { new DenominationCountDto { DenominationId = note500.Id, Quantity = 1 } },
            VarianceReason = "Scenario H close",
            UpiReconciledAmount = upiPart,
            CardReconciledAmount = cardPart,
            RowVersion = currentShift.RowVersion,
        }, PosJson.Options);
        closeRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var zReport = (await closeRes.ReadEnvelopeAsync<ShiftReportDto>()).Data!;
        zReport.IsFinal.Should().BeTrue();
        zReport.UpiVariance.Should().Be(0m);
        zReport.CardVariance.Should().Be(0m);

        // 8. Day End precheck & sales/payments report consistency.
        var precheck = (await (await manager.GetAsync("/api/day-end/precheck")).ReadEnvelopeAsync<DayEndPrecheckDto>()).Data!;
        precheck.Summary.Bills.Should().BeGreaterThanOrEqualTo(1);
        precheck.Summary.Shifts.Should().Contain(s => s.ShiftId == shift.Id && s.CashNet == cashPart && s.UpiNet == upiPart && s.CardNet == cardPart);

        var dayText = precheck.BusinessDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var paymentsReport = (await (await manager.GetAsync($"/api/reports/payments?from={dayText}&to={dayText}")).ReadEnvelopeAsync<IReadOnlyList<PaymentSummaryRowDto>>()).Data!;
        paymentsReport.Sum(p => p.Net).Should().BeGreaterThanOrEqualTo(bill.GrandTotal);

        var salesReport = (await (await manager.GetAsync($"/api/reports/sales/daily?from={dayText}&to={dayText}")).ReadEnvelopeAsync<IReadOnlyList<DailySalesRowDto>>()).Data!;
        salesReport.Sum(s => s.GrossSales).Should().BeGreaterThanOrEqualTo(bill.GrandTotal);

        if (PostgresTools.Find("pg_dump", null) is not null && PostgresTools.Find("pg_restore", null) is not null)
        {
            var dayEndRes = await manager.PostAsJsonAsync("/api/day-end", new RunDayEndRequest
            {
                BusinessDay = precheck.BusinessDay,
                Overrides = precheck.BlockingItems.Select(i => new DayEndOverrideDto { Code = i.Code, Reason = "Scenario H close" }).ToList(),
            }, PosJson.Options);
            dayEndRes.StatusCode.Should().Be(HttpStatusCode.OK);
        }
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
