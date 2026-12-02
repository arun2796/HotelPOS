using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Orders;

// KIT-001 / ORD-004 / ORD-005 / STK-003: merging two orders moves what the kitchen is already cooking; it never
// cancels it, never takes stock a second time and never accepts a draft.
public class MergeOrdersTests : DatabaseTestBase
{
    public MergeOrdersTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task Merge_KeepsPreparingAndReadyTicketsLiveUnderTheTargetOrder_WithTheirBatchesPreserved()
    {
        var s = await SetupAsync();
        var target = await SendAsync(s, s.TableA, Line(s.Naan, 1));
        var source = await SendAsync(s, s.TableB, Line(s.Naan, 2));
        var sourceTicket = source.Tickets.Single().Id;
        CurrentUser.SignIn(s.Cook, "cook", Roles.Kitchen);
        (await SendAsync(new StartKitchenTicketCommand(sourceTicket))).IsSuccess.Should().BeTrue();
        Realtime.Reset();

        AsManager(s);
        var merged = await SendAsync(new MergeOrdersCommand(new MergeOrdersRequest { TargetOrderId = target.Id, SourceOrderId = source.Id }));

        merged.IsSuccess.Should().BeTrue(merged.Error?.Message);
        var ticket = await QueryAsync(db => db.KitchenOrders.SingleAsync(k => k.Id == sourceTicket));
        ticket.OrderId.Should().Be(target.Id);
        ticket.Status.Should().Be(KitchenOrderStatus.Preparing, "food that is already being cooked is not cancelled by a merge");
        ticket.MergedFromOrderId.Should().Be(source.Id);
        merged.Value.Items.Select(i => (i.Quantity, i.BatchNumber)).Should().BeEquivalentTo(new[] { (1, 1), (2, 2) }, "the source's batch stays its own batch");
        ticket.BatchNumber.Should().Be(2, "ticket and items agree on the batch");
        merged.Value.Tickets.Should().HaveCount(2);
        (await QueryAsync(db => db.Orders.Where(o => o.Id == source.Id).Select(o => o.Status).SingleAsync())).Should().Be(OrderStatus.Cancelled);
        merged.Value.Status.Should().Be(OrderStatus.Preparing, "the target follows its tickets again");
        Realtime.Events.Should().Contain(e => e.EventName == HubEvents.KitchenTicketUpdated);
    }

    [Fact]
    public async Task Merge_DoesNotDeductStockAgain()
    {
        var s = await SetupAsync();
        (await SendAsAdminAsync(new SetMenuItemStockCommand(s.Idli, new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = 10 }))).IsSuccess.Should().BeTrue();
        var target = await SendAsync(s, s.TableA, Line(s.Idli, 3));
        var source = await SendAsync(s, s.TableB, Line(s.Idli, 2));
        (await StockAsync(s.Idli)).Should().Be(5);
        var movementsBefore = await QueryAsync(db => db.StockMovements.CountAsync(m => m.MenuItemId == s.Idli));

        AsManager(s);
        (await SendAsync(new MergeOrdersCommand(new MergeOrdersRequest { TargetOrderId = target.Id, SourceOrderId = source.Id }))).IsSuccess.Should().BeTrue();

        (await StockAsync(s.Idli)).Should().Be(5, "the dishes were already taken when they were sent to the kitchen");
        (await QueryAsync(db => db.StockMovements.CountAsync(m => m.MenuItemId == s.Idli))).Should().Be(movementsBefore, "the merge writes no ledger row");
    }

    [Fact]
    public async Task Merge_RefusesADraftSourceOrDraftTarget()
    {
        var s = await SetupAsync();
        var sent = await SendAsync(s, s.TableA, Line(s.Naan, 1));
        var draft = await SendAsync(s, s.TableB, submit: false, Line(s.Naan, 2));

        AsManager(s);
        var draftSource = await SendAsync(new MergeOrdersCommand(new MergeOrdersRequest { TargetOrderId = sent.Id, SourceOrderId = draft.Id }));
        var draftTarget = await SendAsync(new MergeOrdersCommand(new MergeOrdersRequest { TargetOrderId = draft.Id, SourceOrderId = sent.Id }));

        draftSource.IsFailure.Should().BeTrue();
        draftSource.Error!.Code.Should().Be(ErrorCodes.OrderLocked);
        draftTarget.IsFailure.Should().BeTrue();
        draftTarget.Error!.Code.Should().Be(ErrorCodes.OrderLocked);
        (await QueryAsync(db => db.Orders.Where(o => o.Id == sent.Id || o.Id == draft.Id).Select(o => o.Status).ToListAsync()))
            .Should().NotContain(OrderStatus.Cancelled, "a refused merge changes nothing");
    }

    [Fact]
    public async Task CancelItem_AfterMerge_Succeeds_AndRestoresStockOfTheUnpreparedDish()
    {
        var s = await SetupAsync();
        (await SendAsAdminAsync(new SetMenuItemStockCommand(s.Idli, new SetStockRequest { Mode = StockTrackingMode.Exact, Quantity = 10 }))).IsSuccess.Should().BeTrue();
        var target = await SendAsync(s, s.TableA, Line(s.Naan, 1));
        var source = await SendAsync(s, s.TableB, Line(s.Idli, 2));
        AsManager(s);
        var merged = (await SendAsync(new MergeOrdersCommand(new MergeOrdersRequest { TargetOrderId = target.Id, SourceOrderId = source.Id }))).Value;
        var movedItem = merged.Items.Single(i => i.ItemName == "Idli");

        var cancelled = await SendAsync(new CancelOrderItemCommand(target.Id, movedItem.Id, new CancelOrderItemRequest { Reason = "Customer changed mind" }));

        cancelled.IsSuccess.Should().BeTrue(cancelled.Error?.Message);
        cancelled.Value.Items.Single(i => i.Id == movedItem.Id).Status.Should().Be(OrderItemStatus.Cancelled);
        (await StockAsync(s.Idli)).Should().Be(10, "the dish had not been prepared, so it goes back");
    }

    private sealed record Setup(int TableA, int TableB, int Naan, int Idli, int Waiter, int Manager, int Cook);

    private async Task<Setup> SetupAsync()
    {
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
        var section = await SendAsync(new CreateSectionCommand(new CreateSectionRequest { Name = "Ground Floor", SortOrder = 1 }));
        var tableA = await SendAsync(new CreateTableCommand(new CreateTableRequest { Code = "T01", SectionId = section.Value.Id, Capacity = 4 }));
        var tableB = await SendAsync(new CreateTableCommand(new CreateTableRequest { Code = "T02", SectionId = section.Value.Id, Capacity = 4 }));
        var category = await SendAsync(new CreateCategoryCommand(new CreateCategoryRequest { Name = "Mains", SortOrder = 1 }));
        var station = await QueryAsync(db => db.PreparationStations.Where(p => p.Code == "MAIN").Select(p => p.Id).FirstAsync());

        async Task<int> ItemAsync(string name)
        {
            var r = await SendAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
            {
                CategoryId = category.Value.Id, Name = name, Price = 50m, PreparationStationId = station,
            }));
            r.IsSuccess.Should().BeTrue(r.Error?.Message);
            return r.Value.Id;
        }

        var setup = new Setup(
            tableA.Value.Id, tableB.Value.Id, await ItemAsync("Naan"), await ItemAsync("Idli"),
            (await CreateUserAsync("waitera", "secret1", Roles.Waiter)).Id,
            (await CreateUserAsync("managerx", "secret1", Roles.Manager)).Id,
            (await CreateUserAsync("cook", "secret1", Roles.Kitchen)).Id);
        Realtime.Reset();
        return setup;
    }

    private void AsManager(Setup s) => CurrentUser.SignIn(s.Manager, "managerx", Roles.Manager);

    private static OrderItemInput Line(int menuItemId, int quantity) => new() { MenuItemId = menuItemId, Quantity = quantity };

    private Task<OrderDetailDto> SendAsync(Setup s, int tableId, params OrderItemInput[] items) => SendAsync(s, tableId, true, items);

    private async Task<OrderDetailDto> SendAsync(Setup s, int tableId, bool submit, params OrderItemInput[] items)
    {
        CurrentUser.SignIn(s.Waiter, "waitera", Roles.Waiter);
        var result = await SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = tableId, GuestCount = 2, Items = items, Submit = submit }));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    private Task<int?> StockAsync(int menuItemId) =>
        QueryAsync(db => db.MenuItems.Where(m => m.Id == menuItemId).Select(m => m.StockRemaining).SingleAsync());
}
