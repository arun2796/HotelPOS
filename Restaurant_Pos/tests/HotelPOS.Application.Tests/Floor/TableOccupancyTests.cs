using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Cash;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// FLR-013: the table is derived from every active group on it by one writer, never from whichever order a command touched last.
public class TableOccupancyTests : CashTestBase
{
    protected override bool OpensCounterShifts => true;

    public TableOccupancyTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task AGroupSubmittingLater_DoesNotHideAnotherGroupsReadyFood()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await CookAsync(v, a.Id);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Ready);
        var b = await GroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: false);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new SubmitOrderCommand(b.Id))).IsSuccess.Should().BeTrue();

        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Ready, "A's food still waits for the waiter; B's submit must not overwrite it");
    }

    [Fact]
    public async Task AGroupAskingForTheBill_IsNotHiddenWhenAnotherGroupSubmits()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await CookAsync(v, a.Id);
        await ServeAsync(v, a.Id);
        var b = await GroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: false);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new RequestBillCommand(a.Id))).IsSuccess.Should().BeTrue();

        (await SendAsync(new SubmitOrderCommand(b.Id))).IsSuccess.Should().BeTrue();

        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Billing);
    }

    [Fact]
    public async Task AnotherGroupsTicketBecomingReady_ShowsOnTheTable_EvenWhenTheOldestGroupIsStillCooking()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var b = await GroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: true);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Preparing);

        await CookAsync(v, b.Id);

        var table = await TableAsync(tableId);
        table.Status.Should().Be(TableStatus.Ready);
        table.CurrentOrderId.Should().Be(a.Id, "the compat pointer is the oldest active group");
    }

    [Fact]
    public async Task SettlingGroupA_LeavesTableBusyWhileGroupBIsSeated()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var b = await GroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: true);
        await CookAsync(v, a.Id);
        await ServeAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var bill = (await SendAsync(new RequestBillCommand(a.Id))).Value;
        AsCashierA(v);

        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));

        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        var table = await TableAsync(tableId);
        table.Status.Should().Be(TableStatus.Preparing, "B is still cooking");
        table.GuestCount.Should().Be(1);
        table.CurrentOrderId.Should().Be(b.Id);
        table.Chairs.OrderBy(c => c.Number).Select(c => c.Status).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Occupied, ChairStatus.Free);
    }

    [Fact]
    public async Task AGroupThatIsNotTheOldestPaying_UpdatesTheGuestCount()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        var b = await GroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: true);
        await GroupAsync(v, tableId, new[] { 3, 4 }, guests: 2, submit: true);
        (await TableAsync(tableId)).GuestCount.Should().Be(4);
        await CookAsync(v, b.Id);
        await ServeAsync(v, b.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var bill = (await SendAsync(new RequestBillCommand(b.Id))).Value;
        AsCashierA(v);

        (await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()))).IsSuccess.Should().BeTrue();

        var table = await TableAsync(tableId);
        table.GuestCount.Should().Be(3);
        table.CurrentOrderId.Should().Be(a.Id);
        table.Status.Should().Be(TableStatus.Preparing);
    }

    [Fact]
    public async Task CancellingTheOnlyGroup_FreesTheTable()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        (await SendAsync(new CancelOrderCommand(a.Id, new CancelOrderRequest { Reason = "Guests left" }))).IsSuccess.Should().BeTrue();

        var table = await TableAsync(tableId);
        table.Status.Should().Be(TableStatus.Available);
        table.GuestCount.Should().BeNull();
        table.CurrentOrderId.Should().BeNull();
    }

    private async Task<OrderDetailDto> GroupAsync(Venue v, int tableId, int[] chairs, int guests, bool submit)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = guests,
            ChairNumbers = chairs,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            Submit = submit,
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value;
    }

    private async Task CookAsync(Venue v, int orderId)
    {
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        foreach (var ticket in (await SendAsync(new GetOrderQuery(orderId))).Value.Tickets.Where(t => t.Status == KitchenOrderStatus.New))
        {
            (await SendAsync(new AcceptKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
            (await SendAsync(new MarkKitchenTicketReadyCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        }
    }

    private async Task ServeAsync(Venue v, int orderId)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new ServeOrderCommand(orderId))).IsSuccess.Should().BeTrue();
    }

    private Task<Table> TableAsync(int tableId) =>
        QueryAsync(db => db.Tables.AsNoTracking().Include(t => t.Chairs).SingleAsync(t => t.Id == tableId));
}
