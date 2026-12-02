using Bunit;
using FluentAssertions;
using HotelPOS.Client.Shared;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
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
