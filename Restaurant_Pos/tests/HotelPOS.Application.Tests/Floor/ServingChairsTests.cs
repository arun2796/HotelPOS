using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Print.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Client UAT 2026-12-10. (1) The waiter picks the chair(s) a dish is for; the KOT names those chairs as the serving destination, never the
// party's other chairs (before: Bill A on chairs 1+2, dish for chair 1, KOT read "Chairs 1,2"). Several chairs share one line: the
// quantity, price and stock are never multiplied. (2) Joined tables: the final invoice keeps each physical table's chairs. (3) A joined
// table shows the shared order's progress, not a bare "Occupied".
public class ServingChairsTests : FloorGroupTestBase
{
    public ServingChairsTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<Result<OrderDetailDto>> AppendAsync(Venue v, int orderId, params OrderItemInput[] items)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        return await SendAsync(new AppendOrderItemsCommand(orderId, new AppendOrderItemsRequest { Items = items }, Guid.NewGuid()));
    }

    private async Task<HotelPOS.Contracts.Print.KitchenTicketDocument> KotOfBatchAsync(Venue v, int orderId, int batch)
    {
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var ticketId = await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == orderId && k.BatchNumber == batch).Select(k => k.Id).SingleAsync());
        var doc = await SendAsync(new GetKitchenTicketDocumentQuery(ticketId));
        doc.IsSuccess.Should().BeTrue(doc.Error?.Message);
        return doc.Value;
    }

    private async Task<HotelPOS.Contracts.Kitchen.KitchenTicketDto> TicketOfBatchAsync(Venue v, int orderId, int batch)
    {
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var ticketId = await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == orderId && k.BatchNumber == batch).Select(k => k.Id).SingleAsync());
        return (await SendAsync(new GetKitchenTicketQuery(ticketId))).Value;
    }

    [Fact]
    public async Task DishForChair1_KotServesT01C1_NotBothChairs_AndALaterDishForChair2_IsItsOwnKot()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var billA = await GroupAsync(v, table, new[] { 1, 2 }, guests: 2, submit: true);
        var c1 = await ChairIdAsync(table, 1);
        var c2 = await ChairIdAsync(table, 2);

        var first = await AppendAsync(v, billA.Id, new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { c1 } });
        first.IsSuccess.Should().BeTrue(first.Error?.Message);
        var kot = await KotOfBatchAsync(v, billA.Id, 2);
        kot.ServingLabel.Should().Be("T01-C1");
        kot.KotHeader.Should().Contain("Serve T01-C1").And.NotContain("Chairs 1,2", "the party's other chair is not where this dish goes");
        kot.Items.Should().ContainSingle().Which.ServingLabel.Should().Be("T01-C1");
        var dto = await TicketOfBatchAsync(v, billA.Id, 2);
        (dto.ServingLabel, dto.ChairsLabel).Should().Be(("T01-C1", "1,2"), "the destination and, separately, the party's chairs as context");

        var second = await AppendAsync(v, billA.Id, new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { c2 } });
        second.IsSuccess.Should().BeTrue(second.Error?.Message);
        var kot2 = await KotOfBatchAsync(v, billA.Id, 3);
        kot2.ServingLabel.Should().Be("T01-C2");
        kot2.Items.Should().ContainSingle("only the new dish is on the additional KOT");
        (await KotOfBatchAsync(v, billA.Id, 2)).ServingLabel.Should().Be("T01-C1", "a reprint of the first KOT still names chair 1");
        second.Value.Id.Should().Be(billA.Id);
        second.Value.GuestCount.Should().Be(2, "choosing where food goes never changes the seating");
    }

    [Fact]
    public async Task TwoDosasForChairs1And3_AreOneLineOfTwo_NotFour_AndTheKotNamesBothChairs()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var order = await GroupAsync(v, table, new[] { 1, 2, 3 }, guests: 3, submit: true);
        var c1 = await ChairIdAsync(table, 1);
        var c3 = await ChairIdAsync(table, 3);

        var added = await AppendAsync(v, order.Id, new OrderItemInput { MenuItemId = v.Biryani, Quantity = 2, ServingChairIds = new[] { c3, c1 } });

        added.IsSuccess.Should().BeTrue(added.Error?.Message);
        var line = added.Value.Items.Single(i => i.BatchNumber == 2);
        line.Quantity.Should().Be(2, "selecting two chairs never multiplies the quantity");
        line.LineTotal.Should().Be(500m);
        line.ServingChairIds.Should().BeEquivalentTo(new[] { c1, c3 });
        line.ServingChairsLabel.Should().Be("T01-C1, T01-C3");
        line.ChairId.Should().BeNull("a dish shared by two chairs belongs to neither alone");
        added.Value.Items.Sum(i => i.Quantity).Should().Be(3);
        var kot = await KotOfBatchAsync(v, order.Id, 2);
        kot.ServingLabel.Should().Be("T01-C1, T01-C3");
        kot.Items.Single().Quantity.Should().Be(2);
    }

    [Fact]
    public async Task WholePartyDish_KeepsThePartysChairs_AndMixedDestinationsInOneBatch_NameEachDish()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var order = await GroupAsync(v, table, new[] { 1, 2 }, guests: 2, submit: true);
        var c2 = await ChairIdAsync(table, 2);

        var whole = await KotOfBatchAsync(v, order.Id, 1);
        whole.ServingLabel.Should().Be(SeatingLabel.WholePartyLabel);
        whole.KotHeader.Should().Contain("Chairs 1,2", "a dish for everyone goes to every chair of the party");

        (await AppendAsync(v, order.Id,
            new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { c2 } },
            new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, Notes = "less spicy" })).IsSuccess.Should().BeTrue();
        var mixed = await KotOfBatchAsync(v, order.Id, 2);
        mixed.ServingLabel.Should().Be(SeatingLabel.PerDishLabel);
        mixed.Items.Select(i => i.ServingLabel).Should().BeEquivalentTo(new[] { "T01-C2", null });
    }

    [Fact]
    public async Task AChairOfAnotherBillOrNotSeated_IsRefused_AndNothingIsAdded()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var billA = await GroupAsync(v, table, new[] { 1, 2 }, guests: 2, submit: true);
        var billB = await GroupAsync(v, table, new[] { 3 }, guests: 1, submit: true);
        var c3 = await ChairIdAsync(table, 3);
        var c4 = await ChairIdAsync(table, 4);

        var otherBill = await AppendAsync(v, billA.Id, new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { c3 } });
        var notSeated = await AppendAsync(v, billA.Id, new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { c4 } });

        otherBill.IsSuccess.Should().BeFalse("chair 3 is Bill B's guest");
        notSeated.IsSuccess.Should().BeFalse("chair 4 is not part of this party");
        (await SendAsync(new GetOrderQuery(billA.Id))).Value.Items.Should().ContainSingle();
        billB.Id.Should().NotBe(billA.Id);
    }

    [Fact]
    public async Task AnOlderAppSendingChairIdAlone_StillNamesThatChair()
    {
        var v = await VenueAsync(1);
        var table = v.Tables[0];
        var order = await GroupAsync(v, table, new[] { 1, 2 }, guests: 2, submit: true);
        var c2 = await ChairIdAsync(table, 2);

        (await AppendAsync(v, order.Id, new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ChairId = c2 })).IsSuccess.Should().BeTrue();

        (await KotOfBatchAsync(v, order.Id, 2)).ServingLabel.Should().Be("T01-C2");
    }

    [Fact]
    public async Task JoinedTables_DishesForT01C1AndT02C1_AreTwoChairs_TheInvoiceKeepsBothTables_AndT02FollowsTheOrder()
    {
        var v = await VenueAsync(2);
        var order = await GroupAsync(v, v.Tables[0], new[] { 1, 2 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }))).IsSuccess.Should().BeTrue();
        var t1c1 = await ChairIdAsync(v.Tables[0], 1);
        var t2c1 = await ChairIdAsync(v.Tables[1], 1);
        var current = (await SendAsync(new GetOrderQuery(order.Id))).Value;
        (await SendAsync(new ChangeOrderChairsCommand(order.Id, new[] { t2c1 }, Array.Empty<int>(), ChairReleaseReason.Moved, current.RowVersion, 3))).IsSuccess.Should().BeTrue();

        var food = await AppendAsync(v, order.Id,
            new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingChairIds = new[] { t2c1 } },
            new OrderItemInput { MenuItemId = v.Biryani, Quantity = 2, ServingChairIds = new[] { t1c1, t2c1 } });
        food.IsSuccess.Should().BeTrue(food.Error?.Message);
        food.Value.Items.Where(i => i.BatchNumber == 2).Select(i => i.ServingChairsLabel).Should().BeEquivalentTo(new[] { "T02-C1", "T01-C1, T02-C1" });
        var kot = await KotOfBatchAsync(v, order.Id, 2);
        kot.ServingLabel.Should().Be(SeatingLabel.PerDishLabel);
        kot.SeatingChairs.Should().Be("T01:1,2;T02:1");

        // The joined table shows the shared order's progress (it used to stay "Occupied") and leads to the same order.
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var map = (await SendAsync(new GetTableMapQuery(IncludeInactive: false))).Value.Sections.SelectMany(s => s.Tables).ToList();
        var t1 = map.Single(t => t.Id == v.Tables[0]);
        var t2 = map.Single(t => t.Id == v.Tables[1]);
        t1.Status.Should().NotBe(TableStatus.Occupied);
        t2.Status.Should().Be(t1.Status, "both tables of the party show the shared order's progress");
        t2.CurrentOrderId.Should().Be(order.Id);
        t2.RunningBillTotal.Should().BeNull("the amount is counted once, on the primary");
        (await SendAsync(new GetTableQuery(v.Tables[1]))).Value.Table.Status.Should().Be(t1.Status);
        t2.Chairs.Single(c => c.Number == 1).Status.Should().Be(ChairStatus.Occupied, "the chairs keep their own occupancy");
        t2.Chairs.Where(c => c.Number != 1).Should().OnlyContain(c => c.Status == ChairStatus.Free);

        await CookAsync(v, order.Id);
        await ServeAsync(v, order.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var bill = await SendAsync(new RequestBillCommand(order.Id));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        bill.Value.Items.Sum(i => i.Quantity).Should().Be(4, "one combined bill: 1 + 1 + 2, nothing doubled by the chairs");

        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var preInvoice = (await SendAsync(new GetInvoiceDocumentQuery(bill.Value.Id))).Value;
        preInvoice.SeatingChairs.Should().Be("T01:1,2;T02:1");
        var rows = SeatingLabel.ForDocument(preInvoice.TableCode, preInvoice.BillLetter, preInvoice.ChairNumbers, preInvoice.SeatingChairs).FormatDetailRows();
        rows.Should().Contain(("Tables", "T01 + T02")).And.Contain(("T01 chairs", "1, 2")).And.Contain(("T02 chairs", "1"));

        AsCashierA(v);
        (await SendAsync(new AddPaymentCommand(bill.Value.Id, Card(bill.Value, bill.Value.GrandTotal), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var final = (await SendAsync(new GetInvoiceDocumentQuery(bill.Value.Id))).Value;
        final.InvoiceNumber.Should().NotBeNullOrEmpty();
        final.SeatingChairs.Should().Be("T01:1,2;T02:1");
        final.SeatingLabel.Should().Be("Tables T01 + T02 - Bill A - Chairs T01: 1,2; T02: 1");
        final.GuestCount.Should().Be(3);
    }
}
