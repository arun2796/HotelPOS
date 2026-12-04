using Bunit;
using FluentAssertions;
using HotelPOS.Client.Shared;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

// Phase 5 (MT3, MT4, FLR-005): joined tables stay two tables on the screen. The chair picker draws one block per table, and every
// chair of a group carries its table in its name (T02-C1).
public sealed partial class WaiterScreensTests
{
    private static ChairDto GroupChair(string table, int tableId, int number, ChairStatus status = ChairStatus.Free, string? letter = null, int? orderId = null) =>
        new() { Id = tableId * 100 + number, TableId = tableId, TableCode = table, Number = number, Status = status, BillLetter = letter, ActiveOrderId = orderId };

    private static TableDto JoinedPrimary() => new()
    {
        Id = 1, Code = "T01", SectionName = "Ground Floor", Capacity = 2, Status = TableStatus.Preparing, CurrentOrderId = 7, RowVersion = "R1",
        MergedTableCodes = new[] { "T02" }, MergedTableIds = new[] { 2 },
        Chairs = new[] { GroupChair("T01", 1, 1, ChairStatus.Occupied, "A", 7), GroupChair("T01", 1, 2) },
    };

    private static TableDto JoinedCompanion() => new()
    {
        Id = 2, Code = "T02", SectionName = "Ground Floor", Capacity = 3, Status = TableStatus.Occupied, MergedIntoTableId = 1, MergedIntoTableCode = "T01", RowVersion = "R2",
        Chairs = new[] { GroupChair("T02", 2, 1, ChairStatus.Occupied, "A", 7), GroupChair("T02", 2, 2), GroupChair("T02", 2, 3) },
    };

    [Fact]
    public void ChairPicker_JoinedGroup_RendersQualifiedChairLabelsPerTable()
    {
        var picker = RenderComponent<ChairPicker>(p => p
            .Add(x => x.Table, JoinedPrimary())
            .Add(x => x.Companions, new[] { JoinedCompanion() })
            .Add(x => x.ActiveOrderId, 7));

        var blocks = picker.FindAll("[data-testid=chair-picker-block]");
        blocks.Select(b => b.GetAttribute("data-table-code")).Should().Equal("T01", "T02");
        picker.FindAll("[data-testid=chair-number]").Select(n => n.TextContent.Trim()).Should().Equal("T01-C1", "T01-C2", "T02-C1", "T02-C2", "T02-C3");
        picker.Find("[data-testid=chair-occupancy-badge]").TextContent.Trim().Should().Be("1/2 occupied", "the primary block counts its own chairs");
        picker.Find("[data-testid=chair-block-occupancy][data-table-code=T02]").TextContent.Trim().Should().Be("1/3 occupied");
        picker.FindAll("[data-testid=chair-node]").Should().HaveCount(5);
    }

    // MT5: one ticket for a party on joined tables; every dish says which table it is served at.
    [Fact]
    public void TicketCard_JoinedTables_ShowsTheTableEachDishIsServedAt()
    {
        var ticket = new HotelPOS.Contracts.Kitchen.KitchenTicketDto
        {
            Id = 1, TicketNumber = "1001-1-MAIN", OrderId = 1, OrderNumber = 1001, BatchNumber = 1, TableCode = "T01", WaiterName = "Asha", StationCode = "MAIN", Status = KitchenOrderStatus.New, CreatedAtUtc = DateTime.UtcNow,
            Items = new[]
            {
                new HotelPOS.Contracts.Kitchen.KitchenTicketItemDto { OrderItemId = 1, Name = "Dosa", Quantity = 4, ServingTableCode = "T01" },
                new HotelPOS.Contracts.Kitchen.KitchenTicketItemDto { OrderItemId = 2, Name = "Idli", Quantity = 6, ServingTableCode = "T02" },
                new HotelPOS.Contracts.Kitchen.KitchenTicketItemDto { OrderItemId = 3, Name = "Tea", Quantity = 1 },
            },
        };

        Services.AddSingleton(NSubstitute.Substitute.For<HotelPOS.Client.Services.IClientHost>());
        var card = RenderComponent<HotelPOS.Client.Pages.Kitchen.TicketCard>(p => p.Add(x => x.Ticket, ticket));

        card.FindAll("[data-testid=ticket-serving-table]").Select(e => e.TextContent.Trim()).Should().Equal("T01", "T02");
    }

    // MT7: combining two active orders is an explicit step; the screen shows what would happen before anything is sent.
    [Fact]
    public async Task Details_CombineOrders_ShowsThePreviewBeforeAnythingIsSent_ThenPostsTheConsolidation()
    {
        var table = Table5(TableStatus.Preparing, 1);
        var other = new OrderSummaryDto { Id = 2, OrderNumber = 1006, OrderType = OrderType.DineIn, TableCode = "T06", WaiterName = "Arun", GuestCount = 2, Status = OrderStatus.Preparing };
        var preview = new ConsolidationPreviewDto
        {
            TargetOrderId = 1, TargetOrderNumber = 1005, TargetTableCode = "T05", CanConsolidate = true, LinesMoved = 2, QuantityMoved = 3, GuestsAfter = 4,
            Sources = new[] { new ConsolidationSourceDto { OrderId = 2, OrderNumber = 1006, TableCode = "T06", WaiterName = "Arun", GuestCount = 2, ItemCount = 2 } },
            Tickets = new[] { new ConsolidationTicketDto { TicketId = 8, TicketNumber = "1006-1-MAIN", FromOrderId = 2, Status = KitchenOrderStatus.Preparing } },
            Warnings = new[] { "Table T06 is freed once its order is combined." },
            RowVersions = new Dictionary<int, string> { [1] = "RV1", [2] = "RV2" },
        };
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => table,
                ("GET", "/api/orders/1") => Detail(OrderStatus.Preparing, canModify: true, KitchenOrderStatus.Preparing),
                ("GET", "/api/orders/active") => new List<OrderSummaryDto> { new() { Id = 1, OrderNumber = 1005, OrderType = OrderType.DineIn, TableCode = "T05", Status = OrderStatus.Preparing }, other },
                ("GET", "/api/orders/consolidation-preview") => preview,
                ("POST", "/api/orders/consolidate") => Detail(OrderStatus.Preparing, canModify: true, KitchenOrderStatus.Preparing),
                _ => null,
            },
        };
        var page = await RenderDetailsAsync(handler, orderId: 1);

        await page.InvokeAsync(() => page.Find("[data-testid=combine-orders]").Click());
        page.WaitForAssertion(() => page.FindAll("[data-testid=combine-candidate]").Should().ContainSingle("the order itself is not offered"));
        handler.Calls.Should().NotContain(c => c.StartsWith("POST /api/orders/consolidate", StringComparison.Ordinal));

        await page.InvokeAsync(() => page.Find("[data-testid=combine-candidate]").Click());
        page.WaitForAssertion(() => page.Find("[data-testid=combine-preview]").TextContent.Should().Contain("2 lines").And.Contain("1 kitchen ticket").And.Contain("4 guests").And.Contain("T06"));
        page.Find("[data-testid=combine-warnings]").TextContent.Should().Contain("T06 is freed");
        handler.Calls.Should().Contain(c => c.Contains("/api/orders/consolidation-preview?targetOrderId=1&sourceOrderIds=2", StringComparison.Ordinal));
        handler.Calls.Should().NotContain(c => c.StartsWith("POST /api/orders/consolidate", StringComparison.Ordinal), "the preview changes nothing");

        await page.InvokeAsync(() => page.Find("[data-testid=confirm-combine]").Click());
        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/consolidate"));
        var body = handler.Bodies[handler.Calls.IndexOf("POST /api/orders/consolidate")];
        body.Should().Contain("\"targetOrderId\":1").And.Contain("\"sourceOrderIds\":[2]").And.Contain("RV2").And.Contain("\"reason\"");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_CombineOrders_ABlockedPreviewCannotBeConfirmed()
    {
        var table = Table5(TableStatus.Preparing, 1);
        var blocked = new ConsolidationPreviewDto { TargetOrderId = 1, TargetOrderNumber = 1005, CanConsolidate = false, BlockedReason = "An order that has a payment cannot be combined with another one." };
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => table,
                ("GET", "/api/orders/1") => Detail(OrderStatus.Preparing, canModify: true, KitchenOrderStatus.Preparing),
                ("GET", "/api/orders/active") => new List<OrderSummaryDto> { new() { Id = 2, OrderNumber = 1006, OrderType = OrderType.DineIn, TableCode = "T06", Status = OrderStatus.Preparing } },
                ("GET", "/api/orders/consolidation-preview") => blocked,
                _ => null,
            },
        };
        var page = await RenderDetailsAsync(handler, orderId: 1);
        await page.InvokeAsync(() => page.Find("[data-testid=combine-orders]").Click());
        page.WaitForAssertion(() => page.FindAll("[data-testid=combine-candidate]").Should().ContainSingle());
        await page.InvokeAsync(() => page.Find("[data-testid=combine-candidate]").Click());

        page.WaitForAssertion(() => page.Find("[data-testid=combine-blocked]").TextContent.Should().Contain("payment"));
        page.Find("[data-testid=confirm-combine]").HasAttribute("disabled").Should().BeTrue();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_CombineOrders_IsNotOfferedOnAFinishedOrder()
    {
        var table = Table5(TableStatus.Occupied, null);
        var paidPage = await RenderDetailsAsync(new RouteHandler { Respond = r => r.RequestUri!.AbsolutePath switch { "/api/tables/5" => table, "/api/orders/1" => PaidOrder(), _ => null } }, orderId: 1);

        paidPage.FindAll("[data-testid=combine-orders]").Should().BeEmpty();
        await StopRealtimeAsync();
    }

    // MT3: a joined table is still a table of its own on the floor, with a link mark naming the group, the shared order and the others.
    [Fact]
    public void TableCard_JoinedTable_ShowsTheLinkBadge_InPlaceOfThePlainMergeChip()
    {
        var primary = JoinedPrimary() with { TableGroupId = 3, IsGroupPrimary = true, GroupOrderNumber = 1001, GroupTableCodes = new[] { "T01", "T02" } };
        var companion = JoinedCompanion() with { TableGroupId = 3, GroupOrderNumber = 1001, GroupTableCodes = new[] { "T01", "T02" } };

        var primaryCard = RenderComponent<TableCard>(p => p.Add(x => x.Table, primary));
        var companionCard = RenderComponent<TableCard>(p => p.Add(x => x.Table, companion));

        primaryCard.Find("[data-testid=table-join-badge]").TextContent.Trim().Should().Be("G3 · #1001 · with T02");
        companionCard.Find("[data-testid=table-join-badge]").TextContent.Trim().Should().Be("G3 · #1001 · with T01");
        primaryCard.FindAll("[data-testid=table-merged-with]").Should().BeEmpty("the badge says it already");
        RenderComponent<TableCard>(p => p.Add(x => x.Table, JoinedPrimary())).FindAll("[data-testid=table-join-badge]").Should().BeEmpty("older data without a group keeps the plain chip");
    }

    [Fact]
    public void ChairPicker_SingleTable_KeepsThePlainChairNumbers()
    {
        var picker = RenderComponent<ChairPicker>(p => p.Add(x => x.Table, JoinedPrimary() with { MergedTableCodes = Array.Empty<string>(), MergedTableIds = Array.Empty<int>() }));

        picker.FindAll("[data-testid=chair-number]").Select(n => n.TextContent.Trim()).Should().Equal("C1", "C2");
        picker.FindAll("[data-testid=chair-picker-block]").Should().BeEmpty();
    }

    [Fact]
    public void ChairPicker_JoinedGroup_ChoosingChairsOnBothTables_ReportsEveryChosenChair()
    {
        IReadOnlyList<int>? chosen = null;
        var selected = new List<int>();
        var picker = RenderComponent<ChairPicker>(p => p
            .Add(x => x.Table, JoinedPrimary())
            .Add(x => x.Companions, new[] { JoinedCompanion() })
            .Add(x => x.SelectedChairIds, selected)
            .Add(x => x.SelectedChairIdsChanged, EventCallback.Factory.Create<IReadOnlyList<int>>(this, ids => { chosen = ids; selected.Clear(); selected.AddRange(ids); })));

        picker.Find("[data-chair-id=102]").Click();
        picker.SetParametersAndRender(p => p.Add(x => x.SelectedChairIds, selected.ToList()));
        picker.Find("[data-chair-id=202]").Click();

        chosen.Should().BeEquivalentTo(new[] { 102, 202 }, "a chair of the companion table counts like any other");
    }
}
