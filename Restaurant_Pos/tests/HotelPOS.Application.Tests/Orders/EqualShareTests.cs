using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Reports.Queries;
using HotelPOS.Application.Tests.Floor;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Orders;

// Phase 5 Task 7 (FLR-009, STK-011, BD-28): the order split no longer has an "equal share" mode (it rewrote real dishes into made-up
// lines); the equal split lives on the bill. Share lines that already exist are marked, never restocked and left out of item reports.
public class EqualShareTests : FloorGroupTestBase
{
    public EqualShareTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<OrderDetailDto> OrderAsync(Venue v, int tableId, params int[] quantities)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId, GuestCount = 2, Submit = true,
            Items = quantities.Select(q => new OrderItemInput { MenuItemId = v.Biryani, Quantity = q }).ToList(),
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value;
    }

    private async Task<int> StockAsync(Venue v) =>
        await QueryAsync(db => db.MenuItems.Where(m => m.Id == v.Biryani).Select(m => m.StockRemaining ?? -1).SingleAsync());

    // What an equal split used to leave behind: one made-up line carrying the real dish id, named "Equal Share k/n (Order #m)".
    private Task MakeLegacyShareLineAsync(int orderItemId, int orderNumber) =>
        QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync($"UPDATE \"OrderItems\" SET \"ItemName\" = 'Equal Share 1/2 (Order #{orderNumber})' WHERE \"Id\" = {orderItemId}");
            await db.Database.ExecuteSqlRawAsync(ShareLineBackfill.Sql);
            return 0;
        });

    [Fact]
    public async Task OrderSplit_EqualShareIsRejected_AndNothingChanges()
    {
        var v = await VenueAsync(1);
        var order = await OrderAsync(v, v.Tables[0], 2);
        var before = await QueryAsync(db => db.Orders.CountAsync());

        var result = await SendAsync(new SplitOrderCommand(order.Id, new SplitOrderRequest { Mode = SplitOrderMode.EqualShare, Parts = 3 }));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.UseBillSplit);
        result.Error.Message.Should().Contain("bill");
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(before, "no child order was made");
        var after = await SendAsync(new GetOrderQuery(order.Id));
        after.Value.Items.Select(i => (i.ItemName, i.Quantity)).Should().Equal(order.Items.Select(i => (i.ItemName, i.Quantity)), "the real dishes stay as they were");
    }

    [Fact]
    public async Task OtherSplitModes_StillWork()
    {
        var v = await VenueAsync(1);
        var order = await OrderAsync(v, v.Tables[0], 1, 2);
        var firstItem = order.Items.OrderBy(i => i.Id).First();

        var split = await SendAsync(new SplitOrderCommand(order.Id, new SplitOrderRequest { Mode = SplitOrderMode.SelectedItems, SelectedItemIds = new[] { firstItem.Id } }));

        split.IsSuccess.Should().BeTrue(split.Error?.Message);
        split.Value.ChildOrders.Should().ContainSingle();
    }

    [Fact]
    public async Task ShareLineBackfill_MarksOnlyTheOldShareLines_AndCanRunTwice()
    {
        var v = await VenueAsync(1);
        var order = await OrderAsync(v, v.Tables[0], 1, 1);
        var share = order.Items.OrderBy(i => i.Id).First();

        await MakeLegacyShareLineAsync(share.Id, order.OrderNumber);
        await QueryAsync(async db => { await db.Database.ExecuteSqlRawAsync(ShareLineBackfill.Sql); return 0; });

        var flags = await QueryAsync(db => db.OrderItems.AsNoTracking().Where(i => i.OrderId == order.Id).OrderBy(i => i.Id).Select(i => i.IsShareLine).ToListAsync());
        flags.Should().Equal(true, false);

    }

    [Fact]
    public async Task ExistingShareLines_AreNotRestockedOnCancel_ButARealDishIs()
    {
        var v = await VenueAsync(2);
        (await SendAsAdminAsync(new SetMenuItemStockCommand(v.Biryani, new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = 10 }))).IsSuccess.Should().BeTrue();
        var shared = await OrderAsync(v, v.Tables[0], 2);
        var real = await OrderAsync(v, v.Tables[1], 3);
        (await StockAsync(v)).Should().Be(5, "two and three dishes were taken when the orders were sent");
        await MakeLegacyShareLineAsync(shared.Items.Single().Id, shared.OrderNumber);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        (await SendAsync(new CancelOrderCommand(shared.Id, new CancelOrderRequest { Reason = "left" }))).IsSuccess.Should().BeTrue();
        (await StockAsync(v)).Should().Be(5, "a share line never took stock, so it gives none back");
        (await QueryAsync(db => db.StockMovements.CountAsync(m => m.OrderId == shared.Id && m.Type == StockMovementType.OrderRelease))).Should().Be(0);

        (await SendAsync(new CancelOrderCommand(real.Id, new CancelOrderRequest { Reason = "left" }))).IsSuccess.Should().BeTrue();
        (await StockAsync(v)).Should().Be(8, "the unprepared real dishes go back");
    }

    [Fact]
    public async Task ExistingShareLines_AreLeftOutOfTheItemReports()
    {
        var v = await VenueAsync(1);
        var order = await OrderAsync(v, v.Tables[0], 1, 2);
        var first = order.Items.OrderBy(i => i.Id).First();
        await MakeLegacyShareLineAsync(first.Id, order.OrderNumber);
        await PayAsync(v, order.Id);

        var items = await SendAsAdminAsync(new GetItemSalesReportQuery(new ReportQuery()));

        items.IsSuccess.Should().BeTrue(items.Error?.Message);
        items.Value.Select(r => r.ItemName).Should().NotContain(n => n.StartsWith("Equal Share", StringComparison.Ordinal));
        items.Value.Single().Quantity.Should().Be(2, "only the real dish is counted");
    }
}
