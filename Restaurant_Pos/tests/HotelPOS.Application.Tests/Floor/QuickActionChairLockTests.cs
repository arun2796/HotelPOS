using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Client UAT 2026-12-11. Home → Quick Action → New order now locks the party's chairs the way the Tables screen does: one held order
// (POST api/tables/{id}/orders with no dishes, Submit = false) owns the chairs before any dish is added. These are the server rules that
// flow relies on: the held order holds the chairs at once, a second device cannot take them, a repeated lock (same key) is the same
// order, the first KOT (dishes saved on the held order, then Submit) names the chosen serving chair, joined tables keep each physical
// chair, and an empty held order that is given up frees its chairs.
public class QuickActionChairLockTests : FloorGroupTestBase
{
    public QuickActionChairLockTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // What the order builder sends on Lock chairs (ChairLocking.BuildRequest): the bill, the chairs, no dishes, not submitted.
    private async Task<Result<OrderDetailDto>> LockAsync(int waiterId, string login, int tableId, string billLetter, IReadOnlyList<int> chairIds, Guid? key = null)
    {
        CurrentUser.SignIn(waiterId, login, Roles.Waiter);
        CurrentUser.DeviceId = null;
        return await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            OrderType = OrderType.DineIn, TableId = tableId, BillLetter = billLetter, GuestCount = chairIds.Count, ChairIds = chairIds, Submit = false,
        }, key ?? Guid.NewGuid()));
    }

    private async Task<HotelPOS.Contracts.Print.KitchenTicketDocument> KotAsync(Venue v, int orderId, int batch)
    {
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var ticketId = await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == orderId && k.BatchNumber == batch).Select(k => k.Id).SingleAsync());
        var doc = await SendAsync(new HotelPOS.Application.Features.Print.Queries.GetKitchenTicketDocumentQuery(ticketId));
        doc.IsSuccess.Should().BeTrue(doc.Error?.Message);
        return doc.Value;
    }

    [Fact]
    public async Task LockedBeforeFood_AnotherWaiterIsRefused_TheFirstKotServesC1_AndTheNextServesC2_OnOneOrder()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var waiter2 = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;
        var c1 = await ChairIdAsync(table, 1);
        var c2 = await ChairIdAsync(table, 2);
        var key = Guid.NewGuid();

        var held = await LockAsync(v.Waiter, "waiter1", table, "A", new[] { c1, c2 }, key);
        held.IsSuccess.Should().BeTrue(held.Error?.Message);
        held.Value.Status.Should().Be(OrderStatus.Draft);
        held.Value.Items.Should().BeEmpty("the chairs are locked before any dish");
        (await ChairStatusesAsync(table)).Take(2).Should().OnlyContain(s => s == ChairStatus.Occupied, "the server holds the chairs at once");

        // A second tap or a retry after a lost answer (same key) is the same held order, never a second bill.
        var again = await LockAsync(v.Waiter, "waiter1", table, "A", new[] { c1, c2 }, key);
        again.IsSuccess.Should().BeTrue(again.Error?.Message);
        again.Value.Id.Should().Be(held.Value.Id);

        // Another device cannot take C1 or C2; it can still seat its own party (Bill B) on the free chairs.
        (await LockAsync(waiter2, "waiter2", table, "B", new[] { c1 })).IsSuccess.Should().BeFalse("C1 is locked for Bill A");
        var billB = await LockAsync(waiter2, "waiter2", table, "B", new[] { await ChairIdAsync(table, 3) });
        billB.IsSuccess.Should().BeTrue(billB.Error?.Message);
        billB.Value.Id.Should().NotBe(held.Value.Id);

        // The builder saves the dish on the held order (served to C1 only) and submits: the first KOT names C1, not the whole party.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var saved = await SendAsync(new ReplaceOrderItemsCommand(held.Value.Id, new ReplaceOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { c1 } } },
            RowVersion = held.Value.RowVersion,
        }));
        saved.IsSuccess.Should().BeTrue(saved.Error?.Message);
        var submitted = await SendAsync(new SubmitOrderCommand(held.Value.Id));
        submitted.IsSuccess.Should().BeTrue(submitted.Error?.Message);
        var first = await KotAsync(v, held.Value.Id, 1);
        first.ServingLabel.Should().Be("T01-C1");
        first.KotHeader.Should().Contain("Serve T01-C1");

        // Continuing the same order for C2: an additional KOT on the same order.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var more = await SendAsync(new AppendOrderItemsCommand(held.Value.Id,
            new AppendOrderItemsRequest { Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { c2 } } } }, Guid.NewGuid()));
        more.IsSuccess.Should().BeTrue(more.Error?.Message);
        (await KotAsync(v, held.Value.Id, 2)).ServingLabel.Should().Be("T01-C2");

        var orders = await QueryAsync(db => db.Orders.Where(o => o.TableId == table && o.BillLetter == "A").CountAsync());
        orders.Should().Be(1, "one order for Bill A from lock to the second KOT");
        (await SendAsync(new GetOrderQuery(held.Value.Id))).Value.Items.Sum(i => i.Quantity).Should().Be(2);
    }

    [Fact]
    public async Task JoinedTables_LockKeepsEachPhysicalChair_AndAnEmptyHeldOrderGivenUpFreesItsChairs()
    {
        var v = await VenueAsync(2);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }))).IsSuccess.Should().BeTrue();
        var t1c1 = await ChairIdAsync(v.Tables[0], 1);
        var t2c1 = await ChairIdAsync(v.Tables[1], 1);

        var held = await LockAsync(v.Waiter, "waiter1", v.Tables[0], "A", new[] { t1c1, t2c1 });
        held.IsSuccess.Should().BeTrue(held.Error?.Message);
        (await LinksAsync(held.Value.Id)).Select(l => l.ChairId).Should().BeEquivalentTo(new[] { t1c1, t2c1 }, "T01-C1 and T02-C1 are two chairs");
        (await ChairStatusesAsync(v.Tables[1]))[0].Should().Be(ChairStatus.Occupied);

        // The waiter gives up before any dish (Cancel order on the table screen): no lock is left behind.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var cancelled = await SendAsync(new CancelOrderCommand(held.Value.Id, new CancelOrderRequest { Reason = "Guests left before ordering" }));
        cancelled.IsSuccess.Should().BeTrue(cancelled.Error?.Message);
        (await ChairStatusesAsync(v.Tables[0]))[0].Should().NotBe(ChairStatus.Occupied);
        (await ChairStatusesAsync(v.Tables[1]))[0].Should().NotBe(ChairStatus.Occupied);
        // Ending the group's only order also ends the join (existing rule), so the next party locks T01's chair on T01 alone.
        var relock = await LockAsync(v.Waiter, "waiter1", v.Tables[0], "A", new[] { t1c1 });
        relock.IsSuccess.Should().BeTrue("the chair is free again for the next party: " + relock.Error?.Message);
    }
}
