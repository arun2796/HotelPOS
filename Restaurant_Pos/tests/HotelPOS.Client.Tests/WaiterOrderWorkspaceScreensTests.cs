using Bunit;
using FluentAssertions;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Presentation;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Phase 6 Task 6 (AO2, AO1): adding to an order shows what is already ordered (per KOT, read-only) apart from the new items, with both subtotals.</summary>
public sealed partial class WaiterScreensTests
{
    private static OrderDetailDto TwoBatchOrder() => new()
    {
        Id = 1, OrderNumber = 1005, TableId = 5, TableCode = "T05", BillLetter = "A", SeatingLabel = "T05 · Bill A · Chairs 1,2", WaiterId = Me, WaiterName = "Arun",
        GuestCount = 2, Status = OrderStatus.Preparing, CanModify = true, RowVersion = "RV1", ApproxSubtotal = 360m,
        Items = new[]
        {
            new OrderItemDto { Id = 11, BatchNumber = 1, MenuItemId = 10, ItemName = "Chicken Biryani", DisplayName = "Chicken Biryani", Quantity = 1, UnitPrice = 260m, LineTotal = 260m, Status = OrderItemStatus.Sent, TicketId = 71, TicketStatus = KitchenOrderStatus.Preparing },
            new OrderItemDto { Id = 12, BatchNumber = 2, MenuItemId = 20, ItemName = "Butter Naan", DisplayName = "Butter Naan", Quantity = 2, UnitPrice = 50m, LineTotal = 100m, Status = OrderItemStatus.Sent, TicketId = 72, TicketStatus = KitchenOrderStatus.New },
            new OrderItemDto { Id = 13, BatchNumber = 2, MenuItemId = 21, ItemName = "Garlic Naan", DisplayName = "Garlic Naan", Quantity = 1, UnitPrice = 60m, LineTotal = 60m, Status = OrderItemStatus.Cancelled, TicketId = 72, TicketStatus = KitchenOrderStatus.New },
        },
        Tickets = new[]
        {
            new OrderTicketDto { Id = 71, TicketNumber = "1005-1-MAIN", BatchNumber = 1, StationCode = "MAIN", Status = KitchenOrderStatus.Preparing },
            new OrderTicketDto { Id = 72, TicketNumber = "1005-2-MAIN", BatchNumber = 2, StationCode = "MAIN", Status = KitchenOrderStatus.New },
        },
    };

    [Fact]
    public async Task AppendMode_ShowsExistingBatchesReadOnly_AndNewItemsEditable()
    {
        var handler = AppendRulesHandler(TwoBatchOrder(), () => null!);
        handler.Raw = null;
        var page = await RenderBuilderAsync(handler, orderId: 1);
        await AddButterNaanAsync(page);
        await OpenReviewAsync(page);

        page.Find("[data-testid=order-header]").TextContent.Should().Contain("T05 · Bill A · Chairs 1,2").And.Contain("Order #1005").And.Contain("Arun");
        var batches = page.FindAll("[data-testid=existing-batch]");
        batches.Should().HaveCount(2);
        batches[0].TextContent.Should().Contain("KOT #001").And.Contain("Chicken Biryani").And.Contain(StatusPresentation.For(KitchenOrderStatus.Preparing).Label);
        batches[1].TextContent.Should().Contain("KOT #002").And.Contain("2 × Butter Naan").And.NotContain("Garlic Naan", "a cancelled line is not part of what was ordered");
        page.FindAll("[data-testid=existing-items] button").Should().BeEmpty("sent items are not editable cart lines");
        page.Find("#cart-lines").TextContent.Should().Contain("Butter Naan");
        page.FindAll("#cart-lines button").Should().NotBeEmpty("the new items stay editable");

        page.Find("[data-testid=existing-subtotal]").TextContent.Should().Contain("₹360.00");
        page.Find("[data-testid=new-subtotal]").TextContent.Should().Contain("₹50.00");
        var combined = page.Find("[data-testid=combined-estimate]");
        combined.TextContent.Should().Contain("₹410.00").And.Contain("estimate");
        await StopRealtimeAsync();
    }
}
