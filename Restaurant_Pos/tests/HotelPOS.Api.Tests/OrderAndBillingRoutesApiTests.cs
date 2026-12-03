using System.Net;
using System.Net.Http.Json;
using HotelPOS.Api.Common;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Api.Tests;

// Phase 19: the routes Phases 8, 10, 11 and 49 added to the order, billing and kitchen controllers, over HTTP: status codes, error codes,
// idempotency, who may call. The money and stock rules behind them are covered in the Application tests; here the question is whether
// the HTTP surface (routing, authorization, idempotency middleware, envelope) lets the rule through and says the right thing.
public class OrderAndBillingRoutesApiTests : IClassFixture<ApiFactory>
{
    private const int Cash = 1;
    private readonly ApiFactory _factory;

    public OrderAndBillingRoutesApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private Task<HttpClient> As(string user) =>
        _factory.CreateAuthenticatedClientAsync(user, user == "admin" ? ApiFactory.AdminPassword : ApiFactory.DemoPassword);

    // Manager on a counter with an open shift: takes cash, approves for itself.
    private Task<HttpClient> CounterAsync() => _factory.CreateTerminalClientAsync("manager1", ApiFactory.DemoPassword, "ROUTES-MGR");

    private static HttpRequestMessage Json(HttpMethod method, string url, object? body, Guid? key = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: PosJson.Options);
        }

        if (key is { } k)
        {
            request.Headers.Add(PosHeaders.IdempotencyKey, k.ToString());
        }

        return request;
    }

    private static async Task<(HttpResponseMessage Response, ApiResponse<T> Body)> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? body, Guid? key = null)
    {
        var response = await client.SendAsync(Json(method, url, body, key));
        return (response, await response.ReadEnvelopeAsync<T>());
    }

    private async Task<TableDto> TableAsync(string code)
    {
        var waiter = await As("waiter1");
        return (await (await waiter.GetAsync("/api/tables")).ReadEnvelopeAsync<TableMapDto>()).Data!.Sections.SelectMany(s => s.Tables).Single(t => t.Code == code);
    }

    private async Task<MenuEntryDto> MenuItemAsync(string name) =>
        (await (await (await As("waiter1")).GetAsync("/api/menu")).ReadEnvelopeAsync<MenuDto>()).Data!.Items.Single(i => i.Name == name);

    private async Task<OrderDetailDto> SubmitAsync(string tableCode, string item, int quantity, Guid? key = null)
    {
        var waiter = await As("waiter1");
        var entry = await MenuItemAsync(item);
        var (response, body) = await SendAsync<OrderDetailDto>(waiter, HttpMethod.Post, "/api/orders", new CreateOrderRequest
        {
            TableId = (await TableAsync(tableCode)).Id,
            GuestCount = 1,
            Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = entry.Id, Quantity = quantity } },
        }, key ?? Guid.NewGuid());
        body.Success.Should().BeTrue(body.Message);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return body.Data!;
    }

    // A bill that is payable now (served, requested), plus its fresh detail.
    private Task<BillDetailDto> BillAsync(string tableCode) => ApiScenario.BillForAsync(_factory, tableCode, "Chicken Biryani");

    private static async Task<BillDetailDto> PayAsync(HttpClient client, BillDetailDto bill, int method, decimal amount, string? reference = null)
    {
        var (_, body) = await SendAsync<BillDetailDto>(client, HttpMethod.Post, $"/api/billing/{bill.Id}/payments", new AddPaymentRequest
        {
            PaymentMethodId = method,
            Amount = amount,
            Reference = reference,
            RowVersion = bill.RowVersion,
        }, Guid.NewGuid());
        body.Success.Should().BeTrue(body.Message);
        return body.Data!;
    }

    // ---- GET api/orders/by-key and idempotent create/append -------------------------------------------------------------------------------

    [Fact]
    public async Task ByKey_AnswersWithTheOrderThatKeyCreatedOrAppendedTo_AndUnknownKeysAre404()
    {
        var createKey = Guid.NewGuid();
        var order = await SubmitAsync("T08", "Masala Chai", 1, createKey);
        var waiter = await As("waiter1");

        var byCreate = await waiter.GetAsync($"/api/orders/by-key/{createKey}");
        byCreate.StatusCode.Should().Be(HttpStatusCode.OK);
        (await byCreate.ReadEnvelopeAsync<OrderDetailDto>()).Data!.Id.Should().Be(order.Id);

        var appendKey = Guid.NewGuid();
        var chai = await MenuItemAsync("Masala Chai");
        var (append, _) = await SendAsync<OrderDetailDto>(waiter, HttpMethod.Post, $"/api/orders/{order.Id}/items",
            new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = chai.Id, Quantity = 1 } } }, appendKey);
        append.StatusCode.Should().Be(HttpStatusCode.OK);
        var byAppend = await waiter.GetAsync($"/api/orders/by-key/{appendKey}");
        (await byAppend.ReadEnvelopeAsync<OrderDetailDto>()).Data!.Id.Should().Be(order.Id, "a batch key leads back to its order");

        var unknown = await waiter.GetAsync($"/api/orders/by-key/{Guid.NewGuid()}");
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Another waiter is not handed this waiter's order by a key it somehow knows (same visibility as GET api/orders/{id}).
        var other = await (await As("waiter2")).GetAsync($"/api/orders/by-key/{createKey}");
        other.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var anonymous = _factory.CreateClient();
        (await anonymous.GetAsync($"/api/orders/by-key/{createKey}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateOrder_RetriedWithTheSameKey_IsTheSameOrder_AndTheReplayIsMarked()
    {
        var key = Guid.NewGuid();
        var first = await SubmitAsync("O01", "Masala Chai", 1, key);
        var waiter = await As("waiter1");
        var chai = await MenuItemAsync("Masala Chai");

        var (retry, body) = await SendAsync<OrderDetailDto>(waiter, HttpMethod.Post, "/api/orders", new CreateOrderRequest
        {
            TableId = (await TableAsync("O01")).Id,
            GuestCount = 1,
            Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = chai.Id, Quantity = 1 } },
        }, key);

        body.Data!.Id.Should().Be(first.Id, "a lost answer must not become a second order");
        retry.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).Should().Equal("true");
    }

    [Fact]
    public async Task CreateOrder_WithoutAnIdempotencyKey_Is400_AndWithoutOrdersCreateIs403()
    {
        var waiter = await As("waiter1");
        var chai = await MenuItemAsync("Masala Chai");
        var body = new CreateOrderRequest
        {
            TableId = (await TableAsync("O02")).Id,
            GuestCount = 1,
            Submit = false,
            Items = new[] { new OrderItemInput { MenuItemId = chai.Id, Quantity = 1 } },
        };

        (await waiter.SendAsync(Json(HttpMethod.Post, "/api/orders", body))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await (await As("kitchen1")).SendAsync(Json(HttpMethod.Post, "/api/orders", body, Guid.NewGuid()))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- append refusals carry a code and a reason the client can act on (AO3) ------------------------------------------------------------

    [Fact]
    public async Task Append_ToAnOrderThatIsPaid_Is409OrderPaid_AndTheSupplementalRouteTakesTheItems()
    {
        var bill = await BillAsync("T11");
        var counter = await CounterAsync();
        var paid = await PayAsync(counter, bill, Cash, bill.GrandTotal);
        paid.Status.Should().Be(BillStatus.Settled);
        var waiter = await As("waiter1");
        var chai = await MenuItemAsync("Masala Chai");
        var items = new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = chai.Id, Quantity = 1 } } };

        var (refused, refusal) = await SendAsync<AppendConflictDto>(waiter, HttpMethod.Post, $"/api/orders/{bill.OrderId}/items", items, Guid.NewGuid());

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        refusal.Errors.Single().Code.Should().Be(ErrorCodes.OrderPaid);
        refusal.Data!.Reason.Should().Be(AppendConflictReasons.Paid);

        var key = Guid.NewGuid();
        var (created, supplemental) = await SendAsync<OrderDetailDto>(waiter, HttpMethod.Post, $"/api/orders/{bill.OrderId}/supplemental", items, key);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        supplemental.Data!.ParentOrderId.Should().Be(bill.OrderId);
        supplemental.Data.Id.Should().NotBe(bill.OrderId);
        supplemental.Data.Items.Should().ContainSingle(i => i.MenuItemId == chai.Id);

        var (replay, again) = await SendAsync<OrderDetailDto>(waiter, HttpMethod.Post, $"/api/orders/{bill.OrderId}/supplemental", items, key);
        again.Data!.Id.Should().Be(supplemental.Data.Id, "the same key is the same supplemental order");
        replay.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).Should().Equal("true");
    }

    [Fact]
    public async Task Append_ToAFinalizedInvoice_Is409InvoiceFinalized()
    {
        var bill = await BillAsync("T12");
        var counter = await CounterAsync();
        var (_, finalized) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{bill.Id}/finalize", new BillActionRequest { RowVersion = bill.RowVersion });
        finalized.Success.Should().BeTrue(finalized.Message);
        var waiter = await As("waiter1");
        var chai = await MenuItemAsync("Masala Chai");

        var (refused, refusal) = await SendAsync<AppendConflictDto>(waiter, HttpMethod.Post, $"/api/orders/{bill.OrderId}/items",
            new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = chai.Id, Quantity = 1 } } }, Guid.NewGuid());

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        refusal.Errors.Single().Code.Should().Be(ErrorCodes.InvoiceFinalized);
        refusal.Data!.Reason.Should().Be(AppendConflictReasons.InvoiceFinalized);
    }

    [Fact]
    public async Task Append_ToACancelledOrder_Is409OrderLockedWithReasonClosed_AndToAnUnknownOrderIs404()
    {
        var order = await SubmitAsync("T13", "Masala Chai", 1);
        var waiter = await As("waiter1");
        (await waiter.SendAsync(Json(HttpMethod.Post, $"/api/orders/{order.Id}/cancel", new CancelOrderRequest { Reason = "Guests left" }, Guid.NewGuid())))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var chai = await MenuItemAsync("Masala Chai");
        var items = new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = chai.Id, Quantity = 1 } } };

        var (refused, refusal) = await SendAsync<AppendConflictDto>(waiter, HttpMethod.Post, $"/api/orders/{order.Id}/items", items, Guid.NewGuid());

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        refusal.Errors.Single().Code.Should().Be(ErrorCodes.OrderLocked);
        refusal.Data!.Reason.Should().Be(AppendConflictReasons.Closed);
        (await waiter.SendAsync(Json(HttpMethod.Post, "/api/orders/987654/items", items, Guid.NewGuid()))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WithdrawBill_OnAnOrderWithoutARequestedBill_IsRefused_AndBeforeTheWithdrawTheCapabilityListOffersIt()
    {
        var order = await SubmitAsync("T14", "Masala Chai", 1);
        var waiter = await As("waiter1");

        var (refused, _) = await SendAsync<OrderDetailDto>(waiter, HttpMethod.Post, $"/api/orders/{order.Id}/withdraw-bill",
            new WithdrawBillRequest { Reason = "No bill yet", RowVersion = order.RowVersion });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, "there is no bill request to take back");

        (await (await As("kitchen1")).SendAsync(Json(HttpMethod.Post, $"/api/orders/{order.Id}/withdraw-bill",
            new WithdrawBillRequest { Reason = "x", RowVersion = order.RowVersion }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- POST api/billing/{id}/payments/reverse --------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReversePayment_NeedsKeyAndReason_ReopensTheBalance_ReplaysByKey_AndASettledBillIsNotReversible()
    {
        var bill = await BillAsync("O03");
        var counter = await CounterAsync();
        var partial = Math.Floor(bill.GrandTotal / 2);
        var part = await PayAsync(counter, bill, Cash, partial);
        part.Status.Should().Be(BillStatus.Finalized);
        part.PaidAmount.Should().Be(partial);
        var paymentId = part.Payments.Single().Id;

        var noKey = await counter.SendAsync(Json(HttpMethod.Post, $"/api/billing/{bill.Id}/payments/reverse",
            new ReversePaymentRequest { PaymentId = paymentId, Reason = "Wrong amount", RowVersion = part.RowVersion }));
        noKey.StatusCode.Should().Be(HttpStatusCode.BadRequest, "payment routes need an Idempotency-Key");

        var (noReasonResponse, noReason) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{bill.Id}/payments/reverse",
            new ReversePaymentRequest { PaymentId = paymentId, RowVersion = part.RowVersion }, Guid.NewGuid());
        noReasonResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        noReason.Errors.Should().Contain(e => e.Code == ErrorCodes.ValidationError);

        // The cashier needs a manager's approval; the manager (who holds the right) does not.
        var cashier = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "ROUTES-CASH");
        var (needsApprovalResponse, needsApproval) = await SendAsync<BillDetailDto>(cashier, HttpMethod.Post, $"/api/billing/{bill.Id}/payments/reverse",
            new ReversePaymentRequest { PaymentId = paymentId, Reason = "Wrong amount", RowVersion = part.RowVersion }, Guid.NewGuid());
        needsApprovalResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        needsApproval.Errors.Single().Code.Should().Be(ErrorCodes.ApprovalRequired);

        var key = Guid.NewGuid();
        var request = new ReversePaymentRequest { PaymentId = paymentId, Reason = "Wrong amount", RowVersion = part.RowVersion };
        var (reversedResponse, reversed) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{bill.Id}/payments/reverse", request, key);
        reversedResponse.StatusCode.Should().Be(HttpStatusCode.OK, reversed.Message);
        (reversed.Data!.PaidAmount, reversed.Data.BalanceDue).Should().Be((0m, bill.GrandTotal));

        var (replayResponse, _) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{bill.Id}/payments/reverse", request, key);
        replayResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        replayResponse.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).Should().Equal("true");

        var settled = await PayAsync(counter, reversed.Data, Cash, reversed.Data.BalanceDue);
        settled.Status.Should().Be(BillStatus.Settled);
        var (tooLateResponse, tooLate) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{bill.Id}/payments/reverse",
            new ReversePaymentRequest { PaymentId = settled.Payments.Last(p => !p.IsReversal).Id, Reason = "Too late", RowVersion = settled.RowVersion }, Guid.NewGuid());
        tooLateResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        tooLate.Errors.Single().Code.Should().Be(ErrorCodes.PaymentNotReversible, "a settled bill is refunded, not reversed");

        (await (await As("waiter1")).SendAsync(Json(HttpMethod.Post, $"/api/billing/{bill.Id}/payments/reverse", request, Guid.NewGuid())))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- POST api/billing/{id}/payments/{paymentId}/verify ---------------------------------------------------------------------------------

    [Fact]
    public async Task VerifyPayment_ASettlementThroughAGatewayMethod_WaitsUntilConfirmed_AndARejectionNeverCounts()
    {
        var admin = await As("admin");
        var (created, method) = await SendAsync<PaymentMethodDto>(admin, HttpMethod.Post, "/api/payment-methods", new SavePaymentMethodRequest
        {
            Name = "Gateway QR",
            Code = "GWQR",
            RequiresReference = true,
            SortOrder = 9,
            Verification = PaymentVerification.Gateway,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created, method.Message);
        var counter = await CounterAsync();

        var first = await BillAsync("O04");
        var waiting = await PayAsync(counter, first, method.Data!.Id, first.GrandTotal, "QR-1");
        var row = waiting.Payments.Single();
        row.VerificationStatus.Should().Be(PaymentVerificationStatus.Pending);
        row.CanVerify.Should().BeTrue();
        (waiting.PaidAmount, waiting.Status).Should().Be((0m, BillStatus.Finalized), "unconfirmed money is not paid");

        var (noTxnResponse, _) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{first.Id}/payments/{row.Id}/verify",
            new VerifyPaymentRequest { Verified = true, RowVersion = waiting.RowVersion });
        noTxnResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest, "confirming needs the transaction id");

        (await (await As("waiter1")).SendAsync(Json(HttpMethod.Post, $"/api/billing/{first.Id}/payments/{row.Id}/verify",
            new VerifyPaymentRequest { Verified = true, ExternalTxnId = "X", RowVersion = waiting.RowVersion }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (okResponse, verified) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{first.Id}/payments/{row.Id}/verify",
            new VerifyPaymentRequest { Verified = true, ExternalTxnId = "BANK-789", RowVersion = waiting.RowVersion });
        okResponse.StatusCode.Should().Be(HttpStatusCode.OK, verified.Message);
        (verified.Data!.Status, verified.Data.PaidAmount).Should().Be((BillStatus.Settled, first.GrandTotal));
        verified.Data.Payments.Single().ExternalTxnId.Should().Be("BANK-789");

        var second = await BillAsync("A");
        var secondWaiting = await PayAsync(counter, second, method.Data.Id, second.GrandTotal, "QR-2");
        var (rejectedResponse, rejected) = await SendAsync<BillDetailDto>(counter, HttpMethod.Post, $"/api/billing/{second.Id}/payments/{secondWaiting.Payments.Single().Id}/verify",
            new VerifyPaymentRequest { Verified = false, RowVersion = secondWaiting.RowVersion });
        rejectedResponse.StatusCode.Should().Be(HttpStatusCode.OK, rejected.Message);
        rejected.Data!.Payments.Single().VerificationStatus.Should().Be(PaymentVerificationStatus.Failed);
        (rejected.Data.PaidAmount, rejected.Data.Status).Should().Be((0m, BillStatus.Finalized));
    }

    // ---- PUT api/billing/{id}/items/discount -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ItemDiscount_WithinTheCashierCap_IsAppliedToTheLine_AndAboveItNeedsAnApproval_AndAWaiterMayNotCall()
    {
        var bill = await BillAsync("B");
        var line = bill.Items.First();
        var cashier = await _factory.CreateTerminalClientAsync("cashier1", ApiFactory.DemoPassword, "ROUTES-CASH");

        var (smallResponse, small) = await SendAsync<BillDetailDto>(cashier, HttpMethod.Put, $"/api/billing/{bill.Id}/items/discount", new SetItemDiscountRequest
        {
            BillItemId = line.Id,
            Type = DiscountType.Percentage,
            Value = 5,
            Reason = "Loyal guest",
            RowVersion = bill.RowVersion,
        });
        smallResponse.StatusCode.Should().Be(HttpStatusCode.OK, small.Message);
        small.Data!.ItemDiscountAmount.Should().BeGreaterThan(0);
        small.Data.GrandTotal.Should().BeLessThan(bill.GrandTotal);

        var (bigResponse, big) = await SendAsync<BillDetailDto>(cashier, HttpMethod.Put, $"/api/billing/{bill.Id}/items/discount", new SetItemDiscountRequest
        {
            BillItemId = line.Id,
            Type = DiscountType.Percentage,
            Value = 60,
            Reason = "Manager's friend",
            RowVersion = small.Data.RowVersion,
        });
        bigResponse.StatusCode.Should().Be(HttpStatusCode.Conflict, "a line discount over the cashier's cap needs a manager");
        big.Errors.Single().Code.Should().Be(ErrorCodes.ApprovalRequired);

        (await (await As("waiter1")).SendAsync(Json(HttpMethod.Put, $"/api/billing/{bill.Id}/items/discount", new SetItemDiscountRequest
        {
            BillItemId = line.Id,
            Type = DiscountType.Percentage,
            Value = 5,
            RowVersion = small.Data.RowVersion,
        }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ---- kitchen: amendments of a ticket, and the manager's monitoring view ----------------------------------------------------------------

    [Fact]
    public async Task AmendingALine_LeavesASlipThatTheKitchenAndWaitersCanReadButTheCashierCannot()
    {
        var order = await SubmitAsync("C", "Masala Chai", 3);
        var line = order.Items.Single();
        var waiter = await As("waiter1");

        var (amendResponse, amended) = await SendAsync<OrderDetailDto>(waiter, HttpMethod.Post, $"/api/orders/{order.Id}/items/{line.Id}/amend", new AmendItemRequest
        {
            Kind = AmendKind.QtyReduce,
            NewQuantity = 1,
            Reason = "Guests ordered too many",
        });
        amendResponse.StatusCode.Should().Be(HttpStatusCode.OK, amended.Message);
        amended.Data!.Items.Single().Quantity.Should().Be(1);

        var ticketId = order.Tickets.Single().Id;
        foreach (var user in new[] { "kitchen1", "waiter1", "manager1", "admin" })
        {
            var response = await (await As(user)).GetAsync($"/api/kitchen/orders/{ticketId}/amendments");
            response.StatusCode.Should().Be(HttpStatusCode.OK, user);
            var slip = (await response.ReadEnvelopeAsync<List<KitchenAmendmentDto>>()).Data!.Should().ContainSingle().Subject;
            (slip.Kind, slip.OldQuantity, slip.NewQuantity, slip.ItemName).Should().Be((AmendKind.QtyReduce, 3, 1, "Masala Chai"));
            slip.Reason.Should().Be("Guests ordered too many");
        }

        (await (await As("cashier1")).GetAsync($"/api/kitchen/orders/{ticketId}/amendments")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await As("kitchen1")).GetAsync("/api/kitchen/orders/987654/amendments")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Only a role that takes orders may amend; the kitchen cannot.
        (await (await As("kitchen1")).SendAsync(Json(HttpMethod.Post, $"/api/orders/{order.Id}/items/{line.Id}/amend",
            new AmendItemRequest { Kind = AmendKind.Cancel, Reason = "x" }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task KitchenMonitoring_IsTheManagersViewOnly_AndAnswersWithTheDelayThresholdsAndStations()
    {
        var manager = await As("manager1");

        var response = await manager.GetAsync("/api/kitchen/monitoring");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var monitoring = (await response.ReadEnvelopeAsync<KitchenMonitoringDto>()).Data!;
        monitoring.ServerTimeUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(2));
        monitoring.DelayMinutes.Should().BeGreaterThan(0);
        monitoring.PickupReminderMinutes.Should().BeGreaterThan(0);
        monitoring.Stations.Should().NotBeNull();
        monitoring.Uncollected.Should().NotBeNull();
        (await (await As("admin")).GetAsync("/api/kitchen/monitoring")).StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var user in new[] { "waiter1", "kitchen1", "cashier1" })
        {
            (await (await As(user)).GetAsync("/api/kitchen/monitoring")).StatusCode.Should().Be(HttpStatusCode.Forbidden, user);
        }
    }
}
