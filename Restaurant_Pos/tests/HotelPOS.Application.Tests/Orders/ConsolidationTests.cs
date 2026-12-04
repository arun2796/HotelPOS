using HotelPOS.Application.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Application.Tests.Floor;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Kitchen;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Orders;

// Phase 5 Task 5 (FLR-007, MT7, BD-27): putting active orders together is an explicit step with a preview: the original orders and their
// KOT numbers stay on record, nothing is cooked or counted twice, and nobody consolidates what is not theirs.
public class ConsolidationTests : FloorGroupTestBase
{
    public ConsolidationTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private async Task<OrderDetailDto> SentOrderAsync(Venue v, int tableId, int guests, int quantity = 1, int? waiter = null, string name = "waiter1")
    {
        CurrentUser.SignIn(waiter ?? v.Waiter, name, Roles.Waiter);
        var order = await SendAsync(new CreateOrderCommand(new CreateOrderRequest
        {
            TableId = tableId,
            GuestCount = guests,
            Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = quantity } },
            Submit = true,
        }));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        return order.Value;
    }

    private async Task StartCookingAsync(Venue v, int orderId)
    {
        CurrentUser.SignIn(v.Cook, "cook", Roles.Kitchen);
        foreach (var ticket in (await SendAsync(new GetOrderQuery(orderId))).Value.Tickets.Where(t => t.Status == KitchenOrderStatus.New))
        {
            (await SendAsync(new AcceptKitchenTicketCommand(ticket.Id))).IsSuccess.Should().BeTrue();
        }
    }

    private async Task<Dictionary<int, string>> VersionsAsync(params int[] orderIds)
    {
        var versions = new Dictionary<int, string>();
        foreach (var id in orderIds)
        {
            versions[id] = (await SendAsync(new GetOrderQuery(id))).Value.RowVersion;
        }

        return versions;
    }

    private Task<Common.Results.Result<OrderDetailDto>> ConsolidateAsync(int target, int[] sources, string reason = "The party joined", Dictionary<int, string>? versions = null) =>
        SendAsync(new ConsolidateOrdersCommand(target, sources, versions ?? new Dictionary<int, string>(), reason));

    [Fact]
    public async Task Preview_ListsLinesTicketsAndWarnings_AndChangesNothing()
    {
        var v = await VenueAsync(3);
        var target = await SentOrderAsync(v, v.Tables[0], guests: 2);
        var source = await SentOrderAsync(v, v.Tables[1], guests: 3, quantity: 2);
        await StartCookingAsync(v, source.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var preview = await SendAsync(new GetConsolidationPreviewQuery(target.Id, new[] { source.Id }));

        preview.IsSuccess.Should().BeTrue(preview.Error?.Message);
        var p = preview.Value;
        p.CanConsolidate.Should().BeTrue();
        p.TargetOrderId.Should().Be(target.Id);
        p.Sources.Should().ContainSingle().Which.Should().Match<ConsolidationSourceDto>(s => s.OrderId == source.Id && s.TableCode == "T02" && s.GuestCount == 3);
        p.LinesMoved.Should().Be(1);
        p.QuantityMoved.Should().Be(2);
        p.Tickets.Should().ContainSingle().Which.Should().Match<ConsolidationTicketDto>(t => t.Status == KitchenOrderStatus.Preparing);
        p.GuestsAfter.Should().Be(5);
        p.Warnings.Should().Contain(w => w.Contains("being prepared", StringComparison.OrdinalIgnoreCase));
        p.Warnings.Should().Contain(w => w.Contains("T02", StringComparison.Ordinal), "the source table is freed");
        (await QueryAsync(db => db.Orders.CountAsync(o => o.Status == OrderStatus.Cancelled))).Should().Be(0, "a preview changes nothing");
        (await QueryAsync(db => db.OrderConsolidations.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task Preview_OfABlockedOrder_SaysWhyAndCannotConsolidate()
    {
        var v = await VenueAsync(2);
        var target = await SentOrderAsync(v, v.Tables[0], guests: 2);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var draft = await SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = v.Tables[1], GuestCount = 1, Items = new[] { new OrderItemInput { MenuItemId = v.Biryani, Quantity = 1 } } }));

        var preview = await SendAsync(new GetConsolidationPreviewQuery(target.Id, new[] { draft.Value.Id }));

        preview.IsSuccess.Should().BeTrue();
        preview.Value.CanConsolidate.Should().BeFalse();
        preview.Value.BlockedReason.Should().Contain("draft");
    }

    [Fact]
    public async Task Preview_MatchesTheCommitResult()
    {
        var v = await VenueAsync(3);
        var target = await SentOrderAsync(v, v.Tables[0], guests: 2);
        var first = await SentOrderAsync(v, v.Tables[1], guests: 1, quantity: 3);
        var second = await SentOrderAsync(v, v.Tables[2], guests: 4);
        var before = (await SendAsync(new GetOrderQuery(target.Id))).Value;
        var preview = (await SendAsync(new GetConsolidationPreviewQuery(target.Id, new[] { first.Id, second.Id }))).Value;

        var done = await ConsolidateAsync(target.Id, new[] { first.Id, second.Id }, versions: await VersionsAsync(target.Id, first.Id, second.Id));

        done.IsSuccess.Should().BeTrue(done.Error?.Message);
        (done.Value.Items.Count - before.Items.Count).Should().Be(preview.LinesMoved);
        (done.Value.Tickets.Count - before.Tickets.Count).Should().Be(preview.Tickets.Count);
        done.Value.GuestCount.Should().Be(preview.GuestsAfter);
        done.Value.Items.Where(i => i.Status != OrderItemStatus.Cancelled).Sum(i => i.Quantity).Should().Be(1 + preview.QuantityMoved);
    }

    [Fact]
    public async Task Consolidate_KeepsOriginalOrderAndKotReferences_NoStockMovement_NoKitchenCancel()
    {
        var v = await VenueAsync(2);
        var target = await SentOrderAsync(v, v.Tables[0], guests: 2);
        var source = await SentOrderAsync(v, v.Tables[1], guests: 3);
        await StartCookingAsync(v, source.Id);
        var sourceTicket = (await SendAsync(new GetOrderQuery(source.Id))).Value.Tickets.Single();
        var movementsBefore = await QueryAsync(db => db.StockMovements.CountAsync());
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var done = await ConsolidateAsync(target.Id, new[] { source.Id }, "Joined tables for a birthday");

        done.IsSuccess.Should().BeTrue(done.Error?.Message);
        var row = await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == source.Id));
        row.Status.Should().Be(OrderStatus.Cancelled, "the original order stays on record");
        row.ConsolidatedIntoOrderId.Should().Be(target.Id);
        row.OrderNumber.Should().Be(source.OrderNumber);
        var link = await QueryAsync(db => db.OrderConsolidations.AsNoTracking().SingleAsync());
        (link.SourceOrderId, link.TargetOrderId, link.ByUserId, link.Reason).Should().Be((source.Id, target.Id, v.Waiter, "Joined tables for a birthday"));
        var ticket = await QueryAsync(db => db.KitchenOrders.AsNoTracking().SingleAsync(k => k.Id == sourceTicket.Id));
        (ticket.OrderId, ticket.TicketNumber, ticket.Status, ticket.MergedFromOrderId).Should().Be((target.Id, sourceTicket.TicketNumber, KitchenOrderStatus.Preparing, source.Id));
        (await QueryAsync(db => db.StockMovements.CountAsync())).Should().Be(movementsBefore);
        done.Value.Tickets.Should().HaveCount(2);
    }

    [Fact]
    public async Task Consolidate_RefusedAfterAnyPayment_AndChangesNothing()
    {
        var v = await VenueAsync(2);
        var target = await SentOrderAsync(v, v.Tables[0], guests: 2);
        var source = await SentOrderAsync(v, v.Tables[1], guests: 1);
        await CookAsync(v, source.Id);
        await ServeAsync(v, source.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var bill = (await SendAsync(new RequestBillCommand(source.Id))).Value;
        AsCashierA(v);
        (await SendAsync(new AddPaymentCommand(bill.Id, Card(bill, 100m), Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var refused = await ConsolidateAsync(target.Id, new[] { source.Id });

        refused.IsFailure.Should().BeTrue();
        refused.Error!.Code.Should().Be(ErrorCodes.OrderLocked);
        (await QueryAsync(db => db.OrderConsolidations.CountAsync())).Should().Be(0);
        (await QueryAsync(db => db.Orders.AsNoTracking().Where(o => o.Id == source.Id).Select(o => o.Status).SingleAsync())).Should().NotBe(OrderStatus.Cancelled);
    }

    [Fact]
    public async Task Consolidate_ByWaiterWhoDoesNotOwnAllSources_IsRefused_ButAManagerMay()
    {
        var v = await VenueAsync(3);
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;
        var mine = await SentOrderAsync(v, v.Tables[0], guests: 2, waiter: other, name: "waiter2");
        var ownedByOther = await SentOrderAsync(v, v.Tables[1], guests: 1);
        var alsoMine = await SentOrderAsync(v, v.Tables[2], guests: 1, waiter: other, name: "waiter2");
        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);

        var refused = await ConsolidateAsync(mine.Id, new[] { ownedByOther.Id, alsoMine.Id });
        var preview = await SendAsync(new GetConsolidationPreviewQuery(mine.Id, new[] { ownedByOther.Id }));

        refused.IsFailure.Should().BeTrue();
        refused.Error!.Code.Should().Be(ErrorCodes.Forbidden);
        preview.IsFailure.Should().BeTrue();
        (await QueryAsync(db => db.Orders.CountAsync(o => o.Status == OrderStatus.Cancelled))).Should().Be(0, "a refused consolidation changes nothing, not even the sources the waiter owns");

        AsManager(v);
        var byManager = await ConsolidateAsync(mine.Id, new[] { ownedByOther.Id, alsoMine.Id });
        byManager.IsSuccess.Should().BeTrue(byManager.Error?.Message);
        byManager.Value.GuestCount.Should().Be(4);
    }

    [Fact]
    public async Task Consolidate_WithAStaleRowVersion_IsAConflict_AndWithoutAReason_IsRefused()
    {
        var v = await VenueAsync(2);
        var target = await SentOrderAsync(v, v.Tables[0], guests: 2);
        var source = await SentOrderAsync(v, v.Tables[1], guests: 1);
        var versions = await VersionsAsync(target.Id, source.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        // another terminal changes the source after the versions were read
        (await SendAsync(new UpdateOrderCommand(source.Id, new UpdateOrderRequest { GuestCount = 2, RowVersion = versions[source.Id] }))).IsSuccess.Should().BeTrue();

        var stale = await ConsolidateAsync(target.Id, new[] { source.Id }, versions: versions);
        var noReason = await ConsolidateAsync(target.Id, new[] { source.Id }, reason: " ");

        stale.IsFailure.Should().BeTrue();
        stale.Error!.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        noReason.IsFailure.Should().BeTrue();
        noReason.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        (await QueryAsync(db => db.OrderConsolidations.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task TheOldMergeRoute_IsAThinWrapper_WithTheSameSafetyRules()
    {
        var v = await VenueAsync(2);
        var target = await SentOrderAsync(v, v.Tables[0], guests: 2);
        var source = await SentOrderAsync(v, v.Tables[1], guests: 1);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var merged = await SendAsync(new MergeOrdersCommand(new MergeOrdersRequest { TargetOrderId = target.Id, SourceOrderId = source.Id }));

        merged.IsSuccess.Should().BeTrue(merged.Error?.Message);
        var link = await QueryAsync(db => db.OrderConsolidations.AsNoTracking().SingleAsync());
        (link.SourceOrderId, link.TargetOrderId).Should().Be((source.Id, target.Id));
        (await QueryAsync(db => db.Orders.AsNoTracking().Where(o => o.Id == source.Id).Select(o => o.ConsolidatedIntoOrderId).SingleAsync())).Should().Be(target.Id);
    }
}
