using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Menu;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Orders;

namespace HotelPOS.Desktop.Tests.Orders;

// Phase 19 wave B: Quick bill (BD-18) and the no-kitchen badge. A counter sale lists only items that need no kitchen.
public sealed partial class OrderBuilderViewModelTests
{
    private static readonly MenuDto CounterMenu = new()
    {
        Version = 4,
        Categories = new[] { new MenuCategoryDto(1, "Hot food", 1), new MenuCategoryDto(3, "Packed", 2) },
        Items = new[]
        {
            new MenuEntryDto { Id = 10, CategoryId = 1, Name = "Chicken Biryani", Price = 260m, IsAvailable = true },
            new MenuEntryDto { Id = 30, CategoryId = 3, Name = "Water bottle", Price = 20m, IsAvailable = true, RequiresPreparation = false },
            new MenuEntryDto { Id = 31, CategoryId = 3, Name = "Packed sweet", Price = 80m, IsAvailable = true, RequiresPreparation = false },
        },
    };

    [Fact]
    public async Task QuickBill_ListsOnlyItemsThatNeedNoKitchen_AndOnlyTheirCategories()
    {
        var vm = await OpenAsync(menu: CounterMenu, context: new OrderBuilderContext(null, string.Empty, OrderBuilderMode.NewOrder, 1, OrderType: OrderType.Takeaway, QuickBill: true));

        vm.IsQuickBill.Should().BeTrue();
        vm.Title.Should().Be("Quick bill · counter sale");
        vm.Categories.Select(c => c.Id).Should().Equal(3);
        vm.Items.Select(i => i.Item.Id).Should().BeEquivalentTo(new[] { 30, 31 });
        vm.Items.Should().OnlyContain(i => !i.ShowNoKitchen, "on the Quick bill screen every tile is a no-kitchen item, so no badge is needed");
        vm.BillOnSend.Should().BeTrue("a counter sale goes straight to its bill");
    }

    [Fact]
    public async Task AnOrdinaryOrder_ListsEverything_AndMarksTheNoKitchenItems()
    {
        var vm = await OpenAsync(menu: CounterMenu, context: new OrderBuilderContext(5, "T05", OrderBuilderMode.NewOrder, 2));

        vm.IsQuickBill.Should().BeFalse();
        vm.Categories.Select(c => c.Id).Should().Equal(1, 3);

        vm.SelectedCategory = vm.Categories.Single(c => c.Id == 1);
        vm.Items.Single().ShowNoKitchen.Should().BeFalse("the biryani goes to the kitchen");

        vm.SelectedCategory = vm.Categories.Single(c => c.Id == 3);
        vm.Items.Should().OnlyContain(i => i.ShowNoKitchen, "the waiter is told these items print no kitchen ticket");
    }
}
