using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HotelPOS.Api.Common;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Print;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Api.Tests;

// Scenarios D & E (HPOS-005, HPOS-F005): Pre-payment bill breakdown (GST, parcel, portions, modifiers, print) & RequestBill idempotency.
public sealed class PrePaymentBillingAndIdempotencyApiTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public PrePaymentBillingAndIdempotencyApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ScenarioD_RequestBill_ProducesCompletePrePaymentBill_WithGstParcelAndPreviewPrint()
    {
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        using var cashier = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILL-E1");

        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).First(t => t.Status == TableStatus.Available);

        var availableItems = menu.Items.Where(i => i.IsAvailable).ToList();
        var parcelEntry = availableItems.FirstOrDefault(i => i.PackagingCharge > 0) ?? availableItems.First();
        var dineInEntry = availableItems.FirstOrDefault(i => i.Id != parcelEntry.Id) ?? availableItems.First();

        static List<int> RequiredMods(MenuDto m, MenuEntryDto e) => m.ModifierGroups
            .Where(g => e.ModifierGroupIds.Contains(g.Id) && g.MinSelections > 0)
            .Select(g => g.Options.First().Id)
            .ToList();

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = table.Id,
                GuestCount = 1,
                Submit = true,
                Items = new[]
                {
                    new OrderItemInput
                    {
                        MenuItemId = dineInEntry.Id,
                        PortionId = dineInEntry.Portions.FirstOrDefault()?.Id,
                        Quantity = 1,
                        SeatCode = $"{table.Code}A",
                        IsParcel = false,
                        ModifierOptionIds = RequiredMods(menu, dineInEntry),
                    },
                    new OrderItemInput
                    {
                        MenuItemId = parcelEntry.Id,
                        PortionId = parcelEntry.Portions.FirstOrDefault()?.Id,
                        Quantity = 2,
                        SeatCode = $"{table.Code}B",
                        IsParcel = true,
                        ModifierOptionIds = RequiredMods(menu, parcelEntry),
                    },
                },
            }, options: PosJson.Options),
        };
        createReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var createRes = await waiter.SendAsync(createReq);
        var createBody = await createRes.Content.ReadAsStringAsync();
        createRes.StatusCode.Should().Be(HttpStatusCode.Created, createBody);
        var order = (await createRes.ReadEnvelopeAsync<OrderDetailDto>()).Data!;

        foreach (var ticket in order.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
            (await waiter.PostAsync($"/api/kitchen/orders/{ticket.Id}/pickup", null)).EnsureSuccessStatusCode();
        }

        // Request bill before any payment is collected.
        var billKey = Guid.NewGuid();
        using var reqBill = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        reqBill.Headers.Add(PosHeaders.IdempotencyKey, billKey.ToString());
        var billRes = await waiter.SendAsync(reqBill);
        billRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var bill = (await billRes.ReadEnvelopeAsync<BillDetailDto>()).Data!;

        bill.Status.Should().Be(BillStatus.Open);
        bill.PaymentStatus.Should().Be(PaymentStatus.Pending);
        bill.InvoiceNumber.Should().BeNull("pre-payment bill must not assign a final statutory tax invoice number");
        bill.PaidAmount.Should().Be(0m);
        bill.BalanceDue.Should().Be(bill.GrandTotal);
        bill.FoodSubtotal.Should().Be(bill.Subtotal - bill.ParcelCharges);
        bill.Items.Should().Contain(i => i.IsParcel);
        if (bill.TaxAmount > 0)
        {
            bill.TaxBreakup.Should().NotBeEmpty();
            bill.TaxBreakup.Sum(t => t.TaxAmount).Should().Be(bill.TaxAmount);
        }

        // Pre-payment preview and PDF download work for Waiter without collecting payment.
        var docRes = await waiter.GetAsync($"/api/print/invoice/{bill.Id}");
        docRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var doc = (await docRes.ReadEnvelopeAsync<InvoiceDocument>()).Data!;
        doc.InvoiceNumber.Should().BeNull();
        doc.BillNumber.Should().Be(bill.BillNumber);
        doc.GrandTotal.Should().Be(bill.GrandTotal);

        var pdfRes = await waiter.GetAsync($"/api/print/invoice/{bill.Id}.pdf?paper=80");
        pdfRes.StatusCode.Should().Be(HttpStatusCode.OK);
        (await pdfRes.Content.ReadAsByteArrayAsync()).Should().NotBeEmpty();

        // Pre-payment bill appears in Cashier pending queue with matching amount.
        var pending = (await (await cashier.GetAsync("/api/billing/pending")).ReadEnvelopeAsync<IReadOnlyList<BillSummaryDto>>()).Data!;
        pending.Should().Contain(b => b.Id == bill.Id && b.GrandTotal == bill.GrandTotal && b.PaidAmount == 0m);
    }

    [Fact]
    public async Task ScenarioE_RequestBillIdempotency_RecoversCommittedBillAfterUnacknowledgedResponse_AndRejectsPayloadMismatch()
    {
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        using var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);

        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).First(t => t.Status == TableStatus.Available);
        var entry = menu.Items.First();

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = table.Id,
                GuestCount = 1,
                Submit = true,
                Items = new[]
                {
                    new OrderItemInput
                    {
                        MenuItemId = entry.Id,
                        PortionId = entry.Portions.FirstOrDefault()?.Id,
                        Quantity = 1,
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

        var key1 = Guid.NewGuid();
        using var req1 = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        req1.Headers.Add(PosHeaders.IdempotencyKey, key1.ToString());
        var firstRes = await waiter.SendAsync(req1);
        firstRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var firstBill = (await firstRes.ReadEnvelopeAsync<BillDetailDto>()).Data!;

        // Simulate committed-but-unacknowledged response / server restart where middleware IdempotencyRecords entry is absent.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.IdempotencyRecords.Where(r => r.Key == key1).ExecuteDeleteAsync();
        }

        // Retry with same key1 must recover the original committed bill (200 OK, same Bill.Id, no duplicates).
        using var retrySameKey = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        retrySameKey.Headers.Add(PosHeaders.IdempotencyKey, key1.ToString());
        var retryRes = await waiter.SendAsync(retrySameKey);
        retryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var recoveredBill = (await retryRes.ReadEnvelopeAsync<BillDetailDto>()).Data!;
        recoveredBill.Id.Should().Be(firstBill.Id);
        recoveredBill.BillNumber.Should().Be(firstBill.BillNumber);

        // Changed payload (splitBySeat=true) with same key1 must be rejected as IdempotencyKeyReused (409).
        using var mismatchReq = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill?splitBySeat=true");
        mismatchReq.Headers.Add(PosHeaders.IdempotencyKey, key1.ToString());
        var mismatchRes = await waiter.SendAsync(mismatchReq);
        mismatchRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Different key2 while bill is still live must fail as InvalidState (409) without creating a duplicate.
        using var differentKeyReq = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        differentKeyReq.Headers.Add(PosHeaders.IdempotencyKey, Guid.NewGuid().ToString());
        var differentKeyRes = await waiter.SendAsync(differentKeyReq);
        differentKeyRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Reopen (voids open pre-payment bill) and regenerate legitimately with a new key3 -> succeeds with a new bill.
        var reopenRes = await manager.PostAsJsonAsync($"/api/billing/{firstBill.Id}/reopen", new ReopenBillRequest
        {
            Reason = "Test regeneration",
            RowVersion = firstBill.RowVersion,
        }, PosJson.Options);
        reopenRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var key3 = Guid.NewGuid();
        using var regenReq = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        regenReq.Headers.Add(PosHeaders.IdempotencyKey, key3.ToString());
        var regenRes = await waiter.SendAsync(regenReq);
        regenRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var regeneratedBill = (await regenRes.ReadEnvelopeAsync<BillDetailDto>()).Data!;
        regeneratedBill.Id.Should().NotBe(firstBill.Id);
    }

    [Fact]
    public async Task ScenarioE_ConcurrentBillRequests_AndHostRestart_NeverCreateDuplicateBills_AndRecoverOriginal()
    {
        using var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        using var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);

        var map = (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        var menu = (await (await waiter.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;
        var table = map.Sections.SelectMany(s => s.Tables).First(t => t.Status == TableStatus.Available);
        var entry = menu.Items.First(i => i.IsAvailable);

        using var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/orders")
        {
            Content = JsonContent.Create(new CreateOrderRequest
            {
                TableId = table.Id,
                GuestCount = 1,
                Submit = true,
                Items = new[]
                {
                    new OrderItemInput
                    {
                        MenuItemId = entry.Id,
                        PortionId = entry.Portions.FirstOrDefault()?.Id,
                        Quantity = 1,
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

        // Fire 5 concurrent requests using the same request key.
        var sharedKey = Guid.NewGuid();
        var tasks = Enumerable.Range(0, 5).Select(async _ =>
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
            req.Headers.Add(PosHeaders.IdempotencyKey, sharedKey.ToString());
            return await waiter.SendAsync(req);
        }).ToList();

        var responses = await Task.WhenAll(tasks);
        var okBills = new List<BillDetailDto>();
        foreach (var res in responses)
        {
            res.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
            if (res.StatusCode == HttpStatusCode.OK)
            {
                okBills.Add((await res.ReadEnvelopeAsync<BillDetailDto>()).Data!);
            }
        }
        okBills.Should().NotBeEmpty();
        var distinctBillIds = okBills.Select(b => b.Id).Distinct().ToList();
        distinctBillIds.Should().ContainSingle();
        var committedId = distinctBillIds[0];

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Bills.CountAsync(b => b.OrderId == order.Id)).Should().Be(1);
        }

        // Spin up a fresh server host instance against the same PostgreSQL DB (simulating real server restart).
        using var restartedFactory = _factory.WithWebHostBuilder(_ => { });
        using var restartedClient = restartedFactory.CreateClient();
        restartedClient.DefaultRequestHeaders.Authorization = waiter.DefaultRequestHeaders.Authorization;

        using var afterRestartReq = new HttpRequestMessage(HttpMethod.Post, $"/api/orders/{order.Id}/request-bill");
        afterRestartReq.Headers.Add(PosHeaders.IdempotencyKey, sharedKey.ToString());
        var afterRestartRes = await restartedClient.SendAsync(afterRestartReq);
        afterRestartRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var recoveredAfterRestart = (await afterRestartRes.ReadEnvelopeAsync<BillDetailDto>()).Data!;
        recoveredAfterRestart.Id.Should().Be(committedId);
    }
}
