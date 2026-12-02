using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 6 Task 6 (AO2, AO1): adding to an order shows what is already ordered (per KOT, read-only) apart from the new items, with both subtotals.
public sealed partial class OrderBuilderViewModelTests
{
    private static OrderDetailDto TwoBatchOrder() => Existing(OrderStatus.Preparing) with
    {
        SeatingLabel = "T05 · Bill A · Chairs 1,2",
        ApproxSubtotal = 360m,
        Items = new[]
        {
            new OrderItemDto { Id = 11, BatchNumber = 1, MenuItemId = 10, ItemName = "Chicken Biryani", DisplayName = "Chicken Biryani", Quantity = 1, UnitPrice = 260m, LineTotal = 260m, Status = OrderItemStatus.Sent, TicketStatus = KitchenOrderStatus.Preparing },
            new OrderItemDto { Id = 12, BatchNumber = 2, MenuItemId = 20, ItemName = "Butter Naan", DisplayName = "Butter Naan", Quantity = 2, UnitPrice = 50m, LineTotal = 100m, Status = OrderItemStatus.Sent, TicketStatus = KitchenOrderStatus.New },
            new OrderItemDto { Id = 13, BatchNumber = 2, MenuItemId = 21, ItemName = "Garlic Naan", DisplayName = "Garlic Naan", Quantity = 1, UnitPrice = 60m, LineTotal = 60m, Status = OrderItemStatus.Cancelled, TicketStatus = KitchenOrderStatus.New },
        },
        Tickets = new[]
        {
            new OrderTicketDto { Id = 71, TicketNumber = "1007-1-MAIN", BatchNumber = 1, StationCode = "MAIN", Status = KitchenOrderStatus.Preparing },
            new OrderTicketDto { Id = 72, TicketNumber = "1007-2-MAIN", BatchNumber = 2, StationCode = "MAIN", Status = KitchenOrderStatus.New },
        },
    };

    [Fact]
    public async Task AppendMode_ShowsExistingBatchesReadOnly_AndNewItemsEditable()
    {
        var vm = await OpenAppendAsync(TwoBatchOrder());

        vm.OrderHeader.Should().Contain("T05 · Bill A · Chairs 1,2").And.Contain("Order #1007").And.Contain("Arun");
        vm.HasExistingItems.Should().BeTrue();
        vm.ExistingBatches.Select(b => b.Title).Should().Equal("KOT #001", "KOT #002");
        vm.ExistingBatches[0].Status.Should().Be(KitchenOrderStatus.Preparing);
        vm.ExistingBatches[1].Lines.Should().ContainSingle("a cancelled line is not part of what was ordered").Which.Quantity.Should().Be(2);
        vm.Cart.Should().ContainSingle("only the new items are cart lines").Which.MenuItemId.Should().Be(20);

        vm.ExistingSubtotal.Should().Be(360m);
        vm.NewSubtotal.Should().Be(50m);
        vm.CombinedEstimate.Should().Be(410m);
        vm.CombinedEstimateText.Should().Contain("estimate");

        vm.Cart[0].Quantity++;
        vm.CombinedEstimate.Should().Be(460m, "the estimate follows the new items");
    }
}
