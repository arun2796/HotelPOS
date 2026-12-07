using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Shifts.Queries;
using HotelPOS.Application.Tests.Floor;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Billing;

// Owner decision 2026-12-05 (final acceptance): the counter combines the waiting bills of two DIFFERENT waiters' tables. waiter1's order A sits on
// T01 (chairs 1-2); waiter2's order B sits on T02 (chairs 1-3) with one ticket Ready and one still Preparing. Both bills are requested, the cashier
// combines A+B (A first, so A is the target and stays waiter1's). The guests do not move: T02's party, chairs and food stay at T02.
public class CrossWaiterCombineTests : FloorGroupTestBase
{
    public CrossWaiterCombineTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private sealed record Scenario(
        Venue V,
        int Waiter2,
        int Waiter3,
        int OrderA,
        int OrderB,
        BillDetailDto BillA,
        BillDetailDto BillB,
        KitchenOrder ReadyTicketB,
        KitchenOrder PreparingTicketB,
        int StockMovementsBefore);

    private async Task<Scenario> ScenarioAsync(bool combine = true)
    {
        var v = await VenueAsync(tableCount: 3);
        var waiter2 = (await CreateUserAsync("waiter2", "secret2", Roles.Waiter)).Id;
        var waiter3 = (await CreateUserAsync("waiter3", "secret3", Roles.Waiter)).Id;

        // A parcel line with a per-line packing charge and a price that leaves paise, so the combined rounding is visible.
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var category = await QueryAsync(db => db.Categories.Select(c => c.Id).FirstAsync());
        var gst = await QueryAsync(db => db.Taxes.Where(t => t.Code == "GST5").Select(t => t.Id).FirstAsync());
        var main = await QueryAsync(db => db.PreparationStations.Where(p => p.Code == "MAIN").Select(p => p.Id).FirstAsync());
        var parotta = await SendAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
        {
            CategoryId = category, Name = "Parotta", Price = 45.30m, TaxId = gst, PreparationStationId = main, PackagingCharge = 10m,
        }));
        parotta.IsSuccess.Should().BeTrue(parotta.Error?.Message);

        // waiter1, T01 chairs 1-2: cooked and carried over.
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        await CookAsync(v, a.Id);
        await ServeAsync(v, a.Id);

        // waiter2, T02 chairs 1-3: batch 1 (biryani + 2 parcel parotta) is Ready, batch 2 (biryani) is still Preparing.
        CurrentUser.SignIn(waiter2, "waiter2", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var b = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[1],
            GuestCount = 3,
            ChairNumbers = new[] { 1, 2, 3 },
            Items = new[]
            {
                new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 },
                new OrderItemInput { MenuItemId = parotta.Value.Id, Quantity = 2, IsParcel = true },
            },
            Submit = true,
        }));
        b.IsSuccess.Should().BeTrue(b.Error?.Message);
        await CookAsync(v, b.Value.Id);
        CurrentUser.SignIn(waiter2, "waiter2", Roles.Waiter);
        var more = await SendAsync(new AppendOrderItemsCommand(b.Value.Id, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }, Guid.NewGuid()));
        more.IsSuccess.Should().BeTrue(more.Error?.Message);
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        var batch2 = (await SendAsync(new GetOrderQuery(b.Value.Id))).Value.Tickets.Single(t => t.Status == KitchenOrderStatus.New);
        (await SendAsync(new AcceptKitchenTicketCommand(batch2.Id))).IsSuccess.Should().BeTrue();
        (await SendAsync(new StartKitchenTicketCommand(batch2.Id))).IsSuccess.Should().BeTrue();

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var billA = await SendAsync(new RequestBillCommand(a.Id));
        billA.IsSuccess.Should().BeTrue(billA.Error?.Message);
        CurrentUser.SignIn(waiter2, "waiter2", Roles.Waiter);
        var billB = await SendAsync(new RequestBillCommand(b.Value.Id));
        billB.IsSuccess.Should().BeTrue(billB.Error?.Message);

        var ticketsB = await QueryAsync(db => db.KitchenOrders.AsNoTracking().Where(k => k.OrderId == b.Value.Id).ToListAsync());
        var ready = ticketsB.Single(t => t.Status == KitchenOrderStatus.Ready);
        var preparing = ticketsB.Single(t => t.Status == KitchenOrderStatus.Preparing);
        var stockBefore = await QueryAsync(db => db.StockMovements.CountAsync());

        if (combine)
        {
            AsCashierA(v);
            var combined = await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { billA.Value.Id, billB.Value.Id } }));
            combined.IsSuccess.Should().BeTrue(combined.Error?.Message);
        }

        return new Scenario(v, waiter2, waiter3, a.Id, b.Value.Id, billA.Value, billB.Value, ready, preparing, stockBefore);
    }

    private async Task<BillDetailDto> LiveBillAsync(int orderId)
    {
        var id = await QueryAsync(db => db.Bills.Where(b => b.OrderId == orderId && b.Status != BillStatus.Voided).Select(b => b.Id).SingleAsync());
        var bill = await SendAsAdminAsync(new HotelPOS.Application.Features.Billing.Queries.GetBillQuery(id));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        return bill.Value;
    }

    private async Task<WaiterTablesOverviewDto> MyTablesAsync(int waiterId, string name)
    {
        CurrentUser.SignIn(waiterId, name, Roles.Waiter);
        CurrentUser.DeviceId = null;
        var result = await SendAsync(new GetMyTablesQuery());
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    // Point 1: who owns the target, and where the moved food goes.
    [Fact]
    public async Task Combine_TargetStaysWithTheFirstBillsWaiter_MovedTicketsKeepTheirT02Header_AndWaiter2HearsAndPicksUpTheirFood()
    {
        var s = await ScenarioAsync();

        var orderB = await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == s.OrderB));
        (orderB.Status, orderB.ConsolidatedIntoOrderId).Should().Be((OrderStatus.Cancelled, s.OrderA));
        var orderA = await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == s.OrderA));
        orderA.WaiterId.Should().Be(s.V.Waiter, "the first chosen bill's order is the target and keeps its waiter");
        orderA.TableId.Should().Be(s.V.Tables[0]);

        var moved = await QueryAsync(db => db.KitchenOrders.AsNoTracking().Where(k => k.MergedFromOrderId == s.OrderB).OrderBy(k => k.Id).ToListAsync());
        moved.Should().HaveCount(2);
        foreach (var ticket in moved)
        {
            var before = ticket.Id == s.ReadyTicketB.Id ? s.ReadyTicketB : s.PreparingTicketB;
            (ticket.OrderId, ticket.TicketNumber, ticket.Status).Should().Be((s.OrderA, before.TicketNumber, before.Status), "KOT number and kitchen state are kept");
            (ticket.TableLabelAtCreate, ticket.ChairsLabelAtCreate, ticket.WaiterNameAtCreate)
                .Should().Be(("T02", "1,2,3", before.WaiterNameAtCreate), "the KOT header is frozen: the food goes to T02");
        }

        CurrentUser.SignIn(s.V.Cook, "cook", Roles.Kitchen);
        var dto = (await SendAsync(new GetKitchenTicketQuery(s.PreparingTicketB.Id))).Value;
        (dto.TableCode, dto.ChairsLabel).Should().Be(("T02", "1,2,3"));

        // The Preparing ticket becomes Ready: the Ready notice names T02 and waiter2 (the client shows it to the event's WaiterId only).
        Realtime.Reset();
        (await SendAsync(new MarkKitchenTicketReadyCommand(s.PreparingTicketB.Id))).IsSuccess.Should().BeTrue();
        var readyEvents = Realtime.Events.Where(e => e.EventName == HubEvents.OrderReady).Select(e => (Payload: (OrderProgressEvent)e.Payload, e.Audience)).ToList();
        readyEvents.Should().ContainSingle();
        var ready = readyEvents.Single();
        (ready.Payload.WaiterId, ready.Payload.TableCode, ready.Payload.TableId).Should().Be((s.Waiter2, "T02", s.V.Tables[1]));
        ready.Payload.ReadyTicketNumbers.Should().Equal(s.PreparingTicketB.TicketNumber);
        ready.Audience.UserIds.Should().Contain(new[] { s.Waiter2, s.V.Waiter });

        // Pickup: waiter2 may confirm the food they ordered; another waiter and the cashier may not.
        CurrentUser.SignIn(s.Waiter3, "waiter3", Roles.Waiter);
        (await SendAsync(new CompleteKitchenTicketCommand(s.ReadyTicketB.Id))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
        AsCashierA(s.V);
        (await SendAsync(new CompleteKitchenTicketCommand(s.ReadyTicketB.Id))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
        CurrentUser.SignIn(s.Waiter2, "waiter2", Roles.Waiter);
        var picked = await SendAsync(new CompleteKitchenTicketCommand(s.ReadyTicketB.Id));
        picked.IsSuccess.Should().BeTrue(picked.Error?.Message);
        (picked.Value.Status, picked.Value.PickupKind).Should().Be((KitchenOrderStatus.Completed, PickupKind.WaiterPickup));

        // waiter1 owns the combined order, so waiter1 may pick up the other moved ticket too.
        CurrentUser.SignIn(s.V.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new CompleteKitchenTicketCommand(s.PreparingTicketB.Id))).IsSuccess.Should().BeTrue();
    }

    // Points 2 and 3: chairs stay with the combined group until Departed; both tables free on Departed; both waiters keep their table card.
    [Fact]
    public async Task Combine_ChairsOfBothTablesStayAllocatedUntilDeparted_AndBothWaitersKeepTheirTableCard()
    {
        var s = await ScenarioAsync();
        var (t1, t2) = (s.V.Tables[0], s.V.Tables[1]);

        (await QueryAsync(db => db.OrderChairs.CountAsync(oc => oc.OrderId == s.OrderB && oc.IsActive))).Should().Be(0, "no chair stays held by the cancelled source");
        (await LinksAsync(s.OrderA)).Where(l => l.IsActive).Select(l => (l.Chair!.TableId, l.Chair.Number))
            .Should().BeEquivalentTo(new[] { (t1, 1), (t1, 2), (t2, 1), (t2, 2), (t2, 3) });
        (await ChairStatusesAsync(t2)).Take(3).Should().OnlyContain(c => c == ChairStatus.AwaitingBill);
        (await TableAsync(t2)).Status.Should().NotBe(TableStatus.Available, "T02's party is still seated");

        var w1 = await MyTablesAsync(s.V.Waiter, "waiter1");
        w1.Tables.Select(t => t.TableCode).Should().BeEquivalentTo(new[] { "T01", "T02" }, "waiter1 owns the combined group, which sits on both tables");
        var w2 = await MyTablesAsync(s.Waiter2, "waiter2");
        w2.Tables.Select(t => t.TableCode).Should().Equal(new[] { "T02" }, "waiter2's guests and food are still at T02");
        w1.TotalOrderAmount.Should().Be((await LiveBillAsync(s.OrderA)).GrandTotal, "one order counted once, even when it spans two tables");

        // Payment: chairs become PaidSeated on both tables; no kitchen ticket is completed by the payment.
        var bill = await LiveBillAsync(s.OrderA);
        AsCashierA(s.V);
        (await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(t1)).Take(2).Should().OnlyContain(c => c == ChairStatus.PaidSeated);
        (await ChairStatusesAsync(t2)).Take(3).Should().OnlyContain(c => c == ChairStatus.PaidSeated);
        (await QueryAsync(db => db.KitchenOrders.CountAsync(k => k.MergedFromOrderId == s.OrderB && k.Status == KitchenOrderStatus.Completed)))
            .Should().Be(0, "payment never completes kitchen tickets");
        (await MyTablesAsync(s.V.Waiter, "waiter1")).Tables.Select(t => t.TableCode).Should().BeEquivalentTo(new[] { "T01", "T02" });
        (await MyTablesAsync(s.Waiter2, "waiter2")).Tables.Select(t => t.TableCode).Should().Equal(new[] { "T02" });

        // waiter2 is not the owner of the combined order: Departed is waiter1's (or a manager's).
        CurrentUser.SignIn(s.Waiter2, "waiter2", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(s.OrderA))).Error!.Code.Should().Be(ErrorCodes.Forbidden);
        CurrentUser.SignIn(s.V.Waiter, "waiter1", Roles.Waiter);
        var departed = await SendAsync(new MarkGroupDepartedCommand(s.OrderA));
        departed.IsSuccess.Should().BeTrue(departed.Error?.Message);

        (await ChairStatusesAsync(t1)).Should().OnlyContain(c => c == ChairStatus.Free);
        (await ChairStatusesAsync(t2)).Should().OnlyContain(c => c == ChairStatus.Free);
        (await QueryAsync(db => db.OrderChairs.CountAsync(oc => oc.IsActive))).Should().Be(0);
        (await TableAsync(t1)).Status.Should().Be(TableStatus.Available);
        var freedT2 = await TableAsync(t2);
        (freedT2.Status, freedT2.GuestCount).Should().Be((TableStatus.Available, (int?)null), "Departed frees T02 too");

        // Food still on the pass keeps the cards until it is picked up.
        (await MyTablesAsync(s.Waiter2, "waiter2")).Tables.Should().BeEmpty("T02's chairs are free and it is no longer a table with a group");
    }

    // Points 4 and 6: one bill = A + B, paid once, one invoice, X-report, no stock or KOT change.
    [Fact]
    public async Task Combine_BillIsTheSumOfBothBills_PaidOnce_OneInvoice_XReportCountsIt_AndHistoryIsKept()
    {
        var s = await ScenarioAsync();
        var bill = await LiveBillAsync(s.OrderA);

        bill.Items.Should().HaveCount(s.BillA.Items.Count + s.BillB.Items.Count);
        bill.Subtotal.Should().Be(s.BillA.Subtotal + s.BillB.Subtotal);
        bill.ParcelCharges.Should().Be(s.BillA.ParcelCharges + s.BillB.ParcelCharges).And.Be(10m, "packing is charged once per parcel line");
        bill.TaxableAmount.Should().Be(s.BillA.TaxableAmount + s.BillB.TaxableAmount);
        bill.TaxAmount.Should().Be(s.BillA.TaxAmount + s.BillB.TaxAmount);
        var unrounded = s.BillA.GrandTotal - s.BillA.RoundOff + s.BillB.GrandTotal - s.BillB.RoundOff;
        bill.GrandTotal.Should().Be(unrounded + bill.RoundOff);
        // The only legitimate difference from paying the two bills separately is one round-off instead of two (at most a rupee: two
        // half-rupee round-ups become one exact figure).
        Math.Abs(bill.GrandTotal - (s.BillA.GrandTotal + s.BillB.GrandTotal)).Should().BeLessThanOrEqualTo(1m);
        bill.Items.Where(i => i.IsParcel).Should().ContainSingle().Which.Quantity.Should().Be(2);

        AsCashierA(s.V);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        (paid.Value.Status, paid.Value.PaidAmount, paid.Value.BalanceDue).Should().Be((BillStatus.Settled, bill.GrandTotal, 0m));
        var orderIds = new[] { s.OrderA, s.OrderB };
        (await QueryAsync(db => db.Bills.CountAsync(b => orderIds.Contains(b.OrderId) && b.InvoiceNumber != null))).Should().Be(1, "one invoice");
        (await QueryAsync(db => db.Bills.Where(b => orderIds.Contains(b.OrderId)).SelectMany(b => b.Payments).SumAsync(p => p.Amount))).Should().Be(bill.GrandTotal);

        var shiftId = await QueryAsync(db => db.CashShifts.Where(x => x.DeviceId == CounterA && x.Status == CashShiftStatus.Open).Select(x => x.Id).SingleAsync());
        (await SendAsync(new GetShiftReportQuery(shiftId))).Value.TotalCollections.Should().Be(bill.GrandTotal, "the X-report counts the combined bill once");

        (await QueryAsync(db => db.StockMovements.CountAsync())).Should().Be(s.StockMovementsBefore, "combining never takes stock again");
        var link = await QueryAsync(db => db.OrderConsolidations.AsNoTracking().SingleAsync());
        (link.SourceOrderId, link.TargetOrderId, link.ByUserId).Should().Be((s.OrderB, s.OrderA, s.V.CashierA));
        (await AuditCountAsync(AuditActions.OrderMerged)).Should().Be(1);
        (await AuditCountAsync(AuditActions.OrderBillWithdrawn)).Should().Be(2, "both waiting bills were withdrawn on record");
        (await QueryAsync(db => db.Bills.CountAsync(b => (b.Id == s.BillA.Id || b.Id == s.BillB.Id) && b.Status == BillStatus.Voided))).Should().Be(2);
        var numbers = await QueryAsync(db => db.KitchenOrders.Where(k => k.MergedFromOrderId == s.OrderB).Select(k => k.TicketNumber).ToListAsync());
        numbers.Should().BeEquivalentTo(new[] { s.ReadyTicketB.TicketNumber, s.PreparingTicketB.TicketNumber });
    }

    // Point 5a: the counter combines while another counter takes payment on one of the two bills.
    [Fact]
    public async Task Combine_RacingAPaymentOnOneOfTheBills_ExactlyOneWins_NoMoneyLost_NoDoubleInvoice()
    {
        var s = await ScenarioAsync(combine: false);
        AsCashierA(s.V);
        AsCashierB(s.V);
        var billB = s.BillB;
        var orderIds = new[] { s.OrderA, s.OrderB };

        var combine = Task.Run(async () =>
        {
            TestCurrentUser.UseUserInThisFlow(s.V.CashierA, "cashierA", Roles.Cashier);
            TestCurrentUser.UseDeviceInThisFlow(CounterA);
            return await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { s.BillA.Id, billB.Id } }));
        });
        var pay = Task.Run(async () =>
        {
            TestCurrentUser.UseUserInThisFlow(s.V.CashierB, "cashierB", Roles.Cashier);
            TestCurrentUser.UseDeviceInThisFlow(CounterB);
            return await SendAsync(new AddPaymentCommand(billB.Id, Cash(billB, billB.GrandTotal, billB.GrandTotal), Guid.NewGuid()));
        });
        await Task.WhenAll(combine, pay);

        (combine.Result.IsSuccess ^ pay.Result.IsSuccess).Should().BeTrue(
            $"exactly one may win (combine: {combine.Result.Error?.Message ?? "ok"}; pay: {pay.Result.Error?.Message ?? "ok"})");
        var payments = await QueryAsync(db => db.Bills.Where(b => orderIds.Contains(b.OrderId)).SelectMany(b => b.Payments).ToListAsync());
        var invoices = await QueryAsync(db => db.Bills.CountAsync(b => orderIds.Contains(b.OrderId) && b.InvoiceNumber != null));
        if (pay.Result.IsSuccess)
        {
            payments.Sum(p => p.Amount).Should().Be(billB.GrandTotal);
            invoices.Should().Be(1);
            (await QueryAsync(db => db.OrderConsolidations.CountAsync())).Should().Be(0);
            (await QueryAsync(db => db.Bills.SingleAsync(b => b.Id == s.BillA.Id))).Status.Should().Be(BillStatus.Open, "bill A was not withdrawn");
        }
        else
        {
            payments.Should().BeEmpty("the payment was refused, so no money is recorded");
            invoices.Should().Be(0);
            (await QueryAsync(db => db.Bills.CountAsync(b => orderIds.Contains(b.OrderId) && b.Status == BillStatus.Open))).Should().Be(1);
        }
    }

    [Fact]
    public async Task Combine_IntoAnOrderStillInTheKitchen_FromAnotherWaitersOrder_Works()
    {
        var s = await ScenarioAsync(combine: false);
        var c = await GroupAsync(s.V, s.V.Tables[2], new[] { 1 }, guests: 1, submit: true);
        CurrentUser.SignIn(s.V.Waiter, "waiter1", Roles.Waiter);
        var billC = await SendAsync(new RequestBillCommand(c.Id));
        billC.IsSuccess.Should().BeTrue(billC.Error?.Message);
        AsCashierB(s.V);

        var combined = await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { billC.Value.Id, s.BillB.Id } }));

        combined.IsSuccess.Should().BeTrue(combined.Error?.Message);
        combined.Value.Items.Should().HaveCount(billC.Value.Items.Count + s.BillB.Items.Count);
    }

    // Point 5b: two counters combine overlapping sets at the same moment.
    [Fact]
    public async Task TwoCountersCombiningOverlappingBills_ExactlyOneWins_AndNothingIsCombinedTwice()
    {
        var s = await ScenarioAsync(combine: false);
        CurrentUser.SignIn(s.V.Waiter, "waiter1", Roles.Waiter);
        var c = await GroupAsync(s.V, s.V.Tables[2], new[] { 1 }, guests: 1, submit: true);
        var billC = await SendAsync(new RequestBillCommand(c.Id));
        billC.IsSuccess.Should().BeTrue(billC.Error?.Message);
        AsCashierA(s.V);
        AsCashierB(s.V);

        var first = Task.Run(async () =>
        {
            TestCurrentUser.UseUserInThisFlow(s.V.CashierA, "cashierA", Roles.Cashier);
            TestCurrentUser.UseDeviceInThisFlow(CounterA);
            return await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { s.BillA.Id, s.BillB.Id } }));
        });
        var second = Task.Run(async () =>
        {
            TestCurrentUser.UseUserInThisFlow(s.V.CashierB, "cashierB", Roles.Cashier);
            TestCurrentUser.UseDeviceInThisFlow(CounterB);
            return await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { billC.Value.Id, s.BillB.Id } }));
        });
        await Task.WhenAll(first, second);

        (first.Result.IsSuccess ^ second.Result.IsSuccess).Should().BeTrue(
            $"exactly one may win (A+B: {first.Result.Error?.Message ?? "ok"}; C+B: {second.Result.Error?.Message ?? "ok"})");
        var consolidations = await QueryAsync(db => db.OrderConsolidations.AsNoTracking().ToListAsync());
        consolidations.Should().ContainSingle().Which.SourceOrderId.Should().Be(s.OrderB);
        var orderIds = new[] { s.OrderA, s.OrderB, c.Id };
        var open = await QueryAsync(db => db.Bills.Include(b => b.Items).Where(b => orderIds.Contains(b.OrderId) && b.Status == BillStatus.Open).ToListAsync());
        open.Should().HaveCount(2, "one combined bill and the untouched one");
        open.SelectMany(b => b.Items).Count().Should().Be(s.BillA.Items.Count + s.BillB.Items.Count + billC.Value.Items.Count, "every line is billed exactly once");
        (await QueryAsync(db => db.OrderChairs.Where(oc => oc.IsActive).GroupBy(oc => oc.ChairId).CountAsync(g => g.Count() > 1))).Should().Be(0);
    }

    // Busy-day simulation 2026-12-07: the everyday counter case is two families who have BOTH finished eating (every ticket picked up,
    // both orders Served). The combine failed with "Order N is Served and cannot be cancelled" because the emptied source order was
    // closed with a plain Cancel, which the state machine refuses from Served.
    [Fact]
    public async Task Combine_WhenBothFamiliesHaveAlreadyBeenServed_Works_AndTheSourceIsClosedAsConsolidated()
    {
        var v = await VenueAsync(tableCount: 3);
        var waiter2 = (await CreateUserAsync("waiter2", "secret2", Roles.Waiter)).Id;
        var a = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        await CookAsync(v, a.Id);
        await ServeAsync(v, a.Id);
        var b = await GroupAsync(v, v.Tables[1], new[] { 1, 2, 3 }, guests: 3, submit: true, waiter: waiter2);
        await CookAsync(v, b.Id);
        CurrentUser.SignIn(waiter2, "waiter2", Roles.Waiter);
        foreach (var ticket in (await SendAsync(new GetOrderQuery(b.Id))).Value.Tickets)
        {
            (await SendAsync(new CompleteKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        }

        (await SendAsync(new GetOrderQuery(b.Id))).Value.Status.Should().Be(OrderStatus.Served, "waiter2 carried every dish");
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var billA = (await SendAsync(new RequestBillCommand(a.Id))).Value;
        CurrentUser.SignIn(waiter2, "waiter2", Roles.Waiter);
        var billB = (await SendAsync(new RequestBillCommand(b.Id))).Value;

        AsCashierA(v);
        var combined = await SendAsync(new CombineBillsCommand(new CombineBillsRequest { BillIds = new[] { billA.Id, billB.Id } }));

        combined.IsSuccess.Should().BeTrue(combined.Error?.Message);
        combined.Value.OrderId.Should().Be(a.Id);
        Math.Abs(combined.Value.GrandTotal - (billA.GrandTotal + billB.GrandTotal)).Should().BeLessThanOrEqualTo(1m);
        combined.Value.Items.Should().HaveCount(billA.Items.Count + billB.Items.Count);
        var source = await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == b.Id));
        source.Status.Should().Be(OrderStatus.Cancelled);
        source.CancelReason.Should().StartWith($"Consolidated into Order #{a.OrderNumber}");
        (await QueryAsync(db => db.OrderChairs.CountAsync(oc => oc.IsActive && oc.OrderId == a.Id))).Should().Be(5, "both families keep their chairs until they leave");
    }
}
