using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Features.Reports.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Final gap closure (merged tables, owner scenario): Table 01 has four chairs, Table 02 six, one party of ten. The two tables are
// joined without losing their layout, the ten chairs are allocated, the party orders and re-orders from both tables, pays one
// combined bill in parts, is marked departed, and every chair is released and the tables are separate again.
public class MergedTableScenarioTests : FloorGroupTestBase
{
    public MergedTableScenarioTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // T01 (4 chairs) and T02 (6 chairs) with a layout position each, T03 (4 chairs) for the other group.
    private async Task<Venue> VenueWithPositionsAsync()
    {
        var v = await VenueAsync(3);
        CurrentUser.SignIn(v.Admin, "admin", Roles.Admin);
        var t2 = await TableAsync(v.Tables[1]);
        (await SendAsync(new UpdateTableCommand(t2.Id, new UpdateTableRequest
        {
            Code = t2.Code, SectionId = t2.SectionId, Capacity = 6, RowVersion = RowVersions.Encode(t2.RowVersion),
        }))).IsSuccess.Should().BeTrue();
        await QueryAsync(async db =>
        {
            var shape = Enum.GetValues<TableShape>()[0];
            var x = 100;
            foreach (var id in v.Tables)
            {
                var table = await db.Tables.SingleAsync(t => t.Id == id);
                table.SetLayout(x, 60, 120, 80, shape, 0);
                x += 200;
            }

            await db.SaveChangesAsync();
            return 0;
        });
        return v;
    }

    private async Task JoinAsync(Venue v)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var joined = await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] }));
        joined.IsSuccess.Should().BeTrue(joined.Error?.Message);
    }

    private async Task<OrderDetailDto> AppendAsync(Venue v, int orderId, int quantity, int servingTable)
    {
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var appended = await SendAsync(new AppendOrderItemsCommand(orderId, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = quantity, ServingTableId = servingTable } },
        }));
        appended.IsSuccess.Should().BeTrue(appended.Error?.Message);
        return appended.Value;
    }

    [Fact]
    public async Task OwnerScenario_TenGuestsOnT01AndT02_OneOrderOneBill_PaidInParts_Departed_EverythingReleased()
    {
        var v = await VenueWithPositionsAsync();
        var layoutBefore = new[] { await TableAsync(v.Tables[0]), await TableAsync(v.Tables[1]) }.Select(t => (t.PosX, t.PosY, t.Capacity)).ToArray();

        // 1. Join the two tables; each keeps its own layout position, capacity and chairs.
        await JoinAsync(v);
        var t1 = await TableAsync(v.Tables[0]);
        var t2 = await TableAsync(v.Tables[1]);
        new[] { t1, t2 }.Select(t => (t.PosX, t.PosY, t.Capacity)).Should().Equal(layoutBefore, "joining never moves or resizes a table");
        (t1.Chairs.Count(c => c.IsActive), t2.Chairs.Count(c => c.IsActive)).Should().Be((4, 6));
        t2.MergedIntoTableId.Should().Be(t1.Id);

        // 2. One party of ten takes all ten chairs, and its first dishes are served at each table.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var shared = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0],
            GuestCount = 10,
            Submit = true,
            Items = new[]
            {
                new OrderItemInput { MenuItemId = v.Biryani, Quantity = 4, ServingTableId = v.Tables[0] },
                new OrderItemInput { MenuItemId = v.Biryani, Quantity = 6, ServingTableId = v.Tables[1] },
            },
        }));
        shared.IsSuccess.Should().BeTrue(shared.Error?.Message);
        var orderId = shared.Value.Id;
        (await LinksAsync(orderId)).Count(l => l.IsActive).Should().Be(10, "all ten chairs are allocated to the one party");
        (await ChairStatusesAsync(v.Tables[0])).Should().OnlyContain(s => s == ChairStatus.Occupied);
        (await ChairStatusesAsync(v.Tables[1])).Should().OnlyContain(s => s == ChairStatus.Occupied);

        // 3. Additional orders from both tables are independent KOT batches of the same shared order.
        await AppendAsync(v, orderId, 2, v.Tables[1]);
        var afterAppends = await AppendAsync(v, orderId, 1, v.Tables[0]);
        afterAppends.Tickets.Select(t => t.BatchNumber).Distinct().Should().HaveCount(3, "first order plus two additional orders are three KOT batches");
        (await QueryAsync(db => db.Orders.CountAsync())).Should().Be(1, "still one order for the whole party");
        afterAppends.Items.Where(i => i.Status != OrderItemStatus.Cancelled)
            .Select(i => (i.Quantity, i.ServingTableCode))
            .Should().BeEquivalentTo(new[] { (4, "T01"), (6, "T02"), (2, "T02"), (1, "T01") }, "each dish keeps the table it is served at");

        // 4. One combined bill for everything, paid in two parts.
        await CookAsync(v, orderId);
        await ServeAsync(v, orderId);
        var bill = (await SendAsync(new RequestBillCommand(orderId))).Value;
        (await QueryAsync(db => db.Bills.CountAsync(b => b.OrderId == orderId))).Should().Be(1, "one combined bill");
        bill.GrandTotal.Should().Be(Math.Round(13m * 250m * 1.05m, 0, MidpointRounding.AwayFromZero), "13 dishes at 250 plus 5% GST on one bill");
        AsCashierA(v);
        var firstPart = await SendAsync(new AddPaymentCommand(bill.Id, Cash(bill, 1000m, 1000m), Guid.NewGuid()));
        firstPart.IsSuccess.Should().BeTrue(firstPart.Error?.Message);
        (await ChairStatusesAsync(v.Tables[0])).Should().OnlyContain(s => s == ChairStatus.AwaitingBill, "a part payment is not a departure: the party still sits with its bill open");
        var rest = await SendAsync(new AddPaymentCommand(bill.Id, Card(firstPart.Value, bill.GrandTotal - 1000m), Guid.NewGuid()));
        rest.IsSuccess.Should().BeTrue(rest.Error?.Message);
        (await ChairStatusesAsync(v.Tables[0])).Should().OnlyContain(s => s == ChairStatus.PaidSeated);
        (await ChairStatusesAsync(v.Tables[1])).Should().OnlyContain(s => s == ChairStatus.PaidSeated);

        // 5. Reports count the one sale once (not once per table).
        var day = DateOnly.FromDateTime(Clock.UtcNow);
        var sales = (await SendAsAdminAsync(new GetDailySalesReportQuery(new ReportQuery { From = day.AddDays(-1), To = day.AddDays(1) }))).Value;
        sales.Sum(r => r.Bills).Should().Be(1);
        sales.Sum(r => r.GrossSales).Should().Be(bill.GrandTotal);

        // 6. Only an explicit Departed frees the chairs and separates the tables.
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(orderId))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(v.Tables[0])).Should().OnlyContain(s => s == ChairStatus.Free);
        (await ChairStatusesAsync(v.Tables[1])).Should().OnlyContain(s => s == ChairStatus.Free);
        var after1 = await TableAsync(v.Tables[0]);
        var after2 = await TableAsync(v.Tables[1]);
        (after1.Status, after2.Status).Should().Be((TableStatus.Available, TableStatus.Available));
        after2.MergedIntoTableId.Should().BeNull("the tables are separate again");
        (await QueryAsync(db => db.TableGroups.AsNoTracking().SingleAsync())).Status.Should().Be(TableGroupStatus.Closed);
        (after1.PosX, after2.PosX).Should().Be((layoutBefore[0].PosX, layoutBefore[1].PosX), "the layout survived the whole visit");
    }

    [Fact]
    public async Task ConcurrentMergeRequestsForTheSameTable_OneWins()
    {
        var v = await VenueWithPositionsAsync();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var gate = new TaskCompletionSource();
        var a = Task.Run(async () => { await gate.Task; return await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[1] })); });
        var b = Task.Run(async () => { await gate.Task; return await SendAsync(new JoinTablesToGroupCommand(v.Tables[2], new[] { v.Tables[1] })); });
        gate.SetResult();

        var results = await Task.WhenAll(a, b);

        results.Count(r => r.IsSuccess).Should().Be(1, "T02 can be in one group only");
        results.Single(r => r.IsFailure).Error!.Message.Should().NotBeNullOrWhiteSpace();
        (await QueryAsync(db => db.TableGroups.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task ExistingOrdersOfOnePartyConsolidate_IntoOneOrderAndOneBill()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var first = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var second = await GroupAsync(v, tableId, new[] { 3, 4 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var combined = await SendAsync(new ConsolidateOrdersCommand(first.Id, new[] { second.Id }, new Dictionary<int, string>(), "One party after all"));

        combined.IsSuccess.Should().BeTrue(combined.Error?.Message);
        combined.Value.Id.Should().Be(first.Id);
        combined.Value.Items.Sum(i => i.Quantity).Should().Be(2);
        (await LinksAsync(first.Id)).Count(l => l.IsActive).Should().Be(4);
        (await SendAsync(new GetOrderQuery(second.Id))).Value.Status.Should().Be(OrderStatus.Cancelled);
        var bill = await SendAsync(new RequestBillCommand(first.Id));
        bill.IsSuccess.Should().BeTrue(bill.Error?.Message);
        bill.Value.GrandTotal.Should().Be(Math.Round(2m * 250m * 1.05m, 0, MidpointRounding.AwayFromZero));
    }

    [Fact]
    public async Task AnUnrelatedCustomersOrder_IsRejected_FromTheMergedGroup()
    {
        var v = await VenueWithPositionsAsync();
        await JoinAsync(v);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var shared = (await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = v.Tables[0], GuestCount = 10, Submit = true,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } },
        }))).Value;

        // Another waiter's customers sit at T03.
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;
        var stranger = await TryGroupAsync(v, v.Tables[2], new[] { 1, 2 }, guests: 2, submit: true, waiter: other);
        stranger.IsSuccess.Should().BeTrue(stranger.Error?.Message);

        // The stranger's order cannot be pulled into the party's bill by the party's waiter ...
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var pulled = await SendAsync(new ConsolidateOrdersCommand(shared.Id, new[] { stranger.Value.Id }, new Dictionary<int, string>(), "mistake"));
        pulled.IsFailure.Should().BeTrue();
        pulled.Error!.Code.Should().Be(ErrorCodes.Forbidden);

        // ... a dish cannot be served at the stranger's table ...
        var wrongServing = await SendAsync(new AppendOrderItemsCommand(shared.Id, new AppendOrderItemsRequest
        {
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1, ServingTableId = v.Tables[2] } },
        }));
        wrongServing.IsFailure.Should().BeTrue();

        // ... and the stranger's table cannot be joined into the group while it has guests.
        var join = await SendAsync(new JoinTablesToGroupCommand(v.Tables[0], new[] { v.Tables[2] }));
        join.IsFailure.Should().BeTrue();

        (await LinksAsync(stranger.Value.Id)).Should().OnlyContain(l => l.IsActive, "the stranger keeps their chairs");
        (await SendAsync(new GetOrderQuery(shared.Id))).Value.Items.Sum(i => i.Quantity).Should().Be(1);
    }
}
