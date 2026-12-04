using System.Net;
using System.Net.Http.Json;
using System.Text;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Print;

namespace HotelPOS.Api.Tests;

public class SeatingLabelDocumentsTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public SeatingLabelDocumentsTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void SeatingLabel_58mmWrap_NeverCutsOffAndTakeawayIsEmpty()
    {
        var label = SeatingLabel.Create("01", "A", new[] { 1, 2 });
        label.FormatHeader().Should().Be("Table 01 - Bill A - Chairs 1,2");
        label.LinesForWidth(32).Should().OnlyContain(l => l.Length <= 32);
        string.Join(" ", label.LinesForWidth(32)).Should().Be("Table 01 - Bill A - Chairs 1,2");

        var wideChairs = SeatingLabel.Create("01", "A", new[] { 1, 2, 3, 4, 5, 6 });
        var lines58 = wideChairs.LinesForWidth(32);
        lines58.Count.Should().BeLessThanOrEqualTo(2);
        lines58.Should().OnlyContain(l => l.Length <= 32);
        string.Join(" - ", lines58).Should().Be("Table 01 - Bill A - Chairs 1,2,3,4,5,6");

        var takeaway = SeatingLabel.FromOrder(OrderType.Takeaway, "TA-99", "A", new[] { 1, 2 });
        takeaway.IsEmpty.Should().BeTrue();
        takeaway.FormatHeader().Should().BeEmpty();
        takeaway.LinesForWidth(32).Should().BeEmpty();
    }

    [Fact]
    public async Task AllDocuments_ShowConsistentSeatingLabel_ForTable01AndTable02_ReprintsKeepOriginalLabel_And_TakeawayOmitsIt()
    {
        var waiter = await _factory.CreateAuthenticatedClientAsync("waiter1", ApiFactory.DemoPassword);
        // Phase 10: a UPI payment needs the cashier's open shift on a terminal (SHIFT_REQUIRED, BD-29); the helper opens one.
        var cashier = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "BILLING-01");
        var kitchen = await _factory.CreateAuthenticatedClientAsync("kitchen1", ApiFactory.DemoPassword);
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);

        var t01 = await FindTableAsync(waiter, "01");
        var t02 = await FindTableAsync(waiter, "02");
        var menu = await MenuAsync(waiter);
        var naan = menu.Items.First(i => i.Name == "Butter Naan");

        // --- 1. Table 01, Bill A, Chairs 1,2 ---
        var o1Resp = await PostJsonAsync(waiter, $"/api/tables/{t01.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "A",
            ChairNumbers = new[] { 1, 2 },
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 2 } },
            Submit = true,
        }, Guid.NewGuid());
        o1Resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order1 = (await o1Resp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        order1.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");

        // Added-item KOT
        var appendResp = await PostJsonAsync(waiter, $"/api/orders/{order1.Id}/items", new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
        }, Guid.NewGuid());
        appendResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var order1AfterAdd = (await appendResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        order1AfterAdd.Tickets.Should().HaveCountGreaterThanOrEqualTo(2);

        // Orders list & Active orders
        var activeList = (await (await waiter.GetAsync("/api/orders/active")).ReadEnvelopeAsync<IReadOnlyList<OrderSummaryDto>>()).Data!;
        activeList.Single(o => o.Id == order1.Id).SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");

        // KOT batch 1 and added-item KOT batch 2
        foreach (var ticket in order1AfterAdd.Tickets)
        {
            var kot = (await (await waiter.GetAsync($"/api/print/kot/{ticket.Id}")).ReadEnvelopeAsync<KitchenTicketDocument>()).Data!;
            kot.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");
            kot.KotHeader.Should().StartWith($"Table 01 - Bill A - Chairs 1,2 - Order #{order1.OrderNumber}");
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        }
        (await waiter.PostAsync($"/api/orders/{order1.Id}/serve", null)).EnsureSuccessStatusCode();

        // Pre-Payment Bill
        var bill1Resp = await PostJsonAsync(waiter, $"/api/orders/{order1.Id}/bill", new { }, Guid.NewGuid());
        bill1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var bill1 = (await bill1Resp.ReadEnvelopeAsync<BillDetailDto>()).Data!;
        bill1.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");
        bill1.BillLetter.Should().Be("A");
        bill1.ChairNumbers.Should().Equal(1, 2);

        var expectedTotal = Math.Round(bill1.TaxableAmount + bill1.TaxAmount, 0, MidpointRounding.AwayFromZero);
        bill1.GrandTotal.Should().Be(expectedTotal);

        // Pay Bill 1 -> freezes seating label on settled invoice + receipt
        var pay1Resp = await PostJsonAsync(cashier, $"/api/billing/{bill1.Id}/payments", new AddPaymentRequest
        {
            PaymentMethodId = 3,
            Amount = bill1.GrandTotal,
            Reference = "UPI-SL-1",
            RowVersion = bill1.RowVersion,
        }, Guid.NewGuid());
        pay1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var paidBill1 = (await pay1Resp.ReadEnvelopeAsync<BillDetailDto>()).Data!;
        paidBill1.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");
        paidBill1.InvoiceNumber.Should().NotBeNullOrWhiteSpace();
        paidBill1.GrandTotal.Should().Be(expectedTotal);

        // Final invoice & receipt keep the original label even though chairs 1,2 are now Free
        var invoice1 = (await (await cashier.GetAsync($"/api/print/invoice/{paidBill1.Id}")).ReadEnvelopeAsync<InvoiceDocument>()).Data!;
        invoice1.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");
        invoice1.BillLetter.Should().Be("A");
        invoice1.ChairNumbers.Should().Equal(1, 2);

        var payment1Id = paidBill1.Payments.First().Id;
        var receipt1 = (await (await cashier.GetAsync($"/api/print/receipt/{payment1Id}")).ReadEnvelopeAsync<ReceiptDocument>()).Data!;
        receipt1.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");

        // Original print (Copy 1) & Reprint / Copy 2 both preserve original label
        var copy1Resp = await PostJsonAsync(cashier, $"/api/print/invoice/{paidBill1.Id}/copies", new ReserveCopyRequest(), Guid.NewGuid());
        copy1Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var copy1Doc = (await copy1Resp.ReadEnvelopeAsync<InvoiceDocument>()).Data!;
        copy1Doc.CopyNumber.Should().Be(1);
        copy1Doc.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");

        var copy2Resp = await PostJsonAsync(cashier, $"/api/print/invoice/{paidBill1.Id}/copies", new ReserveCopyRequest(), Guid.NewGuid());
        copy2Resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var copy2Doc = (await copy2Resp.ReadEnvelopeAsync<InvoiceDocument>()).Data!;
        copy2Doc.CopyNumber.Should().Be(2);
        copy2Doc.CopyLabel.Should().Be("DUPLICATE");
        copy2Doc.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");

        var reprintResp = await cashier.PostAsJsonAsync("/api/print/reprints", new ReprintRequest
        {
            DocumentType = PrintDocumentType.Invoice,
            EntityId = paidBill1.Id,
            Reason = "Customer copy",
        }, PosJson.Options);
        reprintResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // --- 2. Table 02, Bill B, Chairs 3,4 ---
        var o2Resp = await PostJsonAsync(waiter, $"/api/tables/{t02.Id}/orders", new CreateTableOrderRequest
        {
            BillLetter = "B",
            ChairNumbers = new[] { 3, 4 },
            GuestCount = 2,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        o2Resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var order2 = (await o2Resp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        order2.SeatingLabel.Should().Be("Table 02 - Bill B - Chairs 3,4");

        var kot2 = (await (await waiter.GetAsync($"/api/print/kot/{order2.Tickets[0].Id}")).ReadEnvelopeAsync<KitchenTicketDocument>()).Data!;
        kot2.SeatingLabel.Should().Be("Table 02 - Bill B - Chairs 3,4");
        kot2.KotHeader.Should().StartWith($"Table 02 - Bill B - Chairs 3,4 - Order #{order2.OrderNumber}");

        // Move order2 to Table 01 chairs 5,6 -> order2 reflects moved seating, while paidBill1 STILL keeps "Table 01 - Bill A - Chairs 1,2"!
        var moveResp = await PostJsonAsync(manager, $"/api/orders/{order2.Id}/move", new MoveOrderRequest
        {
            TargetTableId = t01.Id,
            TargetChairNumbers = new[] { 5, 6 },
            RowVersion = order2.RowVersion,
        }, Guid.NewGuid());
        moveResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var movedOrder2 = (await moveResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        movedOrder2.SeatingLabel.Should().Be("Table 01 - Bill B - Chairs 5,6");

        var paidBill1Recheck = (await (await cashier.GetAsync($"/api/print/invoice/{paidBill1.Id}")).ReadEnvelopeAsync<InvoiceDocument>()).Data!;
        paidBill1Recheck.SeatingLabel.Should().Be("Table 01 - Bill A - Chairs 1,2");

        // --- 3. Takeaway order: NO seating line ---
        var taResp = await PostJsonAsync(waiter, "/api/orders", new CreateOrderRequest
        {
            OrderType = OrderType.Takeaway,
            GuestCount = 1,
            Items = new[] { new OrderItemInput { MenuItemId = naan.Id, Quantity = 1 } },
            Submit = true,
        }, Guid.NewGuid());
        taResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var taOrder = (await taResp.ReadEnvelopeAsync<OrderDetailDto>()).Data!;
        taOrder.SeatingLabel.Should().BeNull();
        var taKot = (await (await waiter.GetAsync($"/api/print/kot/{taOrder.Tickets[0].Id}")).ReadEnvelopeAsync<KitchenTicketDocument>()).Data!;
        taKot.SeatingLabel.Should().BeNull();
        taKot.KotHeader.Should().NotContain("Table ");

        foreach (var ticket in taOrder.Tickets)
        {
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/start", null)).EnsureSuccessStatusCode();
            (await kitchen.PostAsync($"/api/kitchen/orders/{ticket.Id}/ready", null)).EnsureSuccessStatusCode();
        }
        (await waiter.PostAsync($"/api/orders/{taOrder.Id}/serve", null)).EnsureSuccessStatusCode();
        var taBill = (await (await PostJsonAsync(waiter, $"/api/orders/{taOrder.Id}/bill", new { }, Guid.NewGuid())).ReadEnvelopeAsync<BillDetailDto>()).Data!;
        taBill.SeatingLabel.Should().BeNull();

        // --- 4. Reports CSV includes Bill and Chairs columns ---
        var discCsvBytes = await (await manager.GetAsync("/api/reports/discounts?format=csv")).Content.ReadAsByteArrayAsync();
        var discCsv = Encoding.UTF8.GetString(discCsvBytes);
        discCsv.Should().Contain("Table code,Bill,Chairs");

        var cancCsvBytes = await (await manager.GetAsync("/api/reports/cancellations?format=csv")).Content.ReadAsByteArrayAsync();
        var cancCsv = Encoding.UTF8.GetString(cancCsvBytes);
        cancCsv.Should().Contain("Table code,Bill,Chairs");

        // Cleanup moved order2 and takeaway order
        await PostJsonAsync(manager, $"/api/orders/{movedOrder2.Id}/cancel", new CancelOrderRequest { Reason = "Cleanup" }, Guid.NewGuid());
        await PostJsonAsync(manager, $"/api/orders/{taOrder.Id}/cancel", new CancelOrderRequest { Reason = "Cleanup" }, Guid.NewGuid());
    }

    private async Task<TableDto> FindTableAsync(HttpClient client, string code)
    {
        var map = (await (await client.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!;
        return map.Sections.SelectMany(s => s.Tables).First(t => t.Code == code);
    }

    private async Task<MenuDto> MenuAsync(HttpClient client) =>
        (await (await client.GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!;

    private static Task<HttpResponseMessage> PostJsonAsync<T>(HttpClient client, string url, T body, Guid key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        req.Headers.Add("Idempotency-Key", key.ToString());
        return client.SendAsync(req);
    }
}
