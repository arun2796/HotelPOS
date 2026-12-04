using HotelPOS.Application.Common.Results;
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
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Shared steps for the chair and group scenarios (Phase 4): seat a group on chosen chairs, cook it, serve it, pay it.
public abstract class FloorGroupTestBase : CashTestBase
{
    protected override bool OpensCounterShifts => true;

    protected FloorGroupTestBase(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    protected async Task<OrderDetailDto> GroupAsync(Venue v, int tableId, int[] chairs, int guests, bool submit, int? waiter = null)
    {
        var order = await TryGroupAsync(v, tableId, chairs, guests, submit, waiter);
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value;
    }

    protected async Task<Result<OrderDetailDto>> TryGroupAsync(Venue v, int tableId, int[] chairs, int guests, bool submit, int? waiter = null)
    {
        CurrentUser.SignIn(waiter ?? v.Waiter, "waiter1", Roles.Waiter);
        CurrentUser.DeviceId = null;
        return await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = guests,
            ChairNumbers = chairs,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
            Submit = submit,
        }));
    }

    protected async Task CookAsync(Venue v, int orderId)
    {
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        foreach (var ticket in (await SendAsync(new GetOrderQuery(orderId))).Value.Tickets.Where(t => t.Status == KitchenOrderStatus.New))
        {
            (await SendAsync(new AcceptKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
            (await SendAsync(new MarkKitchenTicketReadyCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        }
    }

    protected async Task ServeAsync(Venue v, int orderId)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new ServeOrderCommand(orderId))).IsSuccess.Should().BeTrue();
    }

    // Cook, serve, ask for the bill and pay it by card at counter A: the group is Paid afterwards.
    protected async Task PayAsync(Venue v, int orderId)
    {
        await CookAsync(v, orderId);
        await ServeAsync(v, orderId);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var bill = (await SendAsync(new RequestBillCommand(orderId))).Value;
        AsCashierA(v);
        var paid = await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, bill.GrandTotal), Guid.NewGuid()));
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
    }

    protected Task<Table> TableAsync(int tableId) =>
        QueryAsync(db => db.Tables.AsNoTracking().Include(t => t.Chairs).SingleAsync(t => t.Id == tableId));

    protected async Task<ChairStatus[]> ChairStatusesAsync(int tableId) =>
        (await TableAsync(tableId)).Chairs.OrderBy(c => c.Number).Select(c => c.Status).ToArray();

    protected Task<List<OrderChair>> LinksAsync(int orderId) =>
        QueryAsync(db => db.OrderChairs.AsNoTracking().Include(oc => oc.Chair).Where(oc => oc.OrderId == orderId).OrderBy(oc => oc.Chair!.Number).ToListAsync());

    protected Task<int> ChairIdAsync(int tableId, int number) =>
        QueryAsync(db => db.Chairs.Where(c => c.TableId == tableId && c.Number == number).Select(c => c.Id).SingleAsync());
}
