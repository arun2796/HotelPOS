using Bunit;
using FluentAssertions;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using Xunit;

namespace HotelPOS.Client.Tests;

// Client UAT 2026-12-09 (merged tables): continuing an order of joined tables names every chair by its table. The bare numbers used to
// read "Chairs 1, 1, 2" for T11-C1, T12-C1, T11-C2 - two different chairs numbered 1.
public sealed partial class WaiterScreensTests
{
    [Fact]
    public async Task Context_AnOrderOnJoinedTables_NamesTheChairsByTable()
    {
        ChairDto Chair(int tableId, string code, int n, int? order) => new()
        {
            Id = tableId * 100 + n, TableId = tableId, TableCode = code, Number = n, ActiveOrderId = order, ActiveOrderNumber = order is null ? null : 1013,
            Status = order is null ? ChairStatus.Free : ChairStatus.Occupied, BillLetter = order is null ? null : "A",
        };
        var t11 = new TableDto
        {
            Id = 5, Code = "T11", SectionName = "First Floor", Capacity = 2, Status = TableStatus.Preparing, CurrentOrderId = 13, RowVersion = "TRV",
            TableGroupId = 4, GroupTableCodes = new[] { "T11", "T12" }, MergedTableCodes = new[] { "T12" }, MergedTableIds = new[] { 6 },
            Chairs = new[] { Chair(5, "T11", 1, 13), Chair(5, "T11", 2, 13) },
            BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 13 } },
        };
        var t12 = new TableDto
        {
            Id = 6, Code = "T12", SectionName = "First Floor", Capacity = 2, Status = TableStatus.Occupied, MergedIntoTableId = 5, MergedIntoTableCode = "T11", RowVersion = "TRV2",
            TableGroupId = 4, GroupTableCodes = new[] { "T11", "T12" },
            Chairs = new[] { Chair(6, "T12", 1, 13), Chair(6, "T12", 2, null) },
        };
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/menu") => Menu,
                ("GET", "/api/tables/5") => new TableDetailDto { Table = t11 },
                ("GET", "/api/tables/6") => new TableDetailDto { Table = t12 },
                ("GET", "/api/orders/13") => new OrderDetailDto
                {
                    Id = 13, OrderNumber = 1013, TableId = 5, TableCode = "T11", BillLetter = "A", ChairNumbers = new[] { 1, 1, 2 }, GuestCount = 3,
                    Status = OrderStatus.Preparing, CanModify = true, WaiterId = Me, WaiterName = "Arun", RowVersion = "RV",
                    Chairs = new[]
                    {
                        new OrderChairDto { ChairId = 501, ChairNumber = 1, TableId = 5, TableCode = "T11", IsActive = true },
                        new OrderChairDto { ChairId = 502, ChairNumber = 2, TableId = 5, TableCode = "T11", IsActive = true },
                        new OrderChairDto { ChairId = 601, ChairNumber = 1, TableId = 6, TableCode = "T12", IsActive = true },
                    },
                },
                _ => null,
            },
        };

        var page = await RenderBuilderAsync(handler, orderId: 13);

        page.WaitForAssertion(() => page.Find("[data-testid=order-context-text]").TextContent.Should().Contain("Chairs T11: 1,2; T12: 1"));
        page.Find("[data-testid=order-context-text]").TextContent.Should().NotContain("1, 1", "two chairs numbered 1 are named by their tables");
        await StopRealtimeAsync();
    }
}
