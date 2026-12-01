using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Menu.Commands;
using HotelPOS.Application.Features.Menu.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Orders;

// Phase 7: the live-stock rules of the master prompt section 7, one test per rule. (Exact count-down/refuse/sell-out/restore on
// cancel, the two-captains race and the ledger already have tests in OrderTests / StockAcceptanceApiTests / PortionOrderTests.)
public class StockRulesTests : DatabaseTestBase
{
    public StockRulesTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private sealed record Setup(int TableId, MenuItemDto Idli, MenuItemDto Naan);

    private async Task<Setup> SetupAsync()
    {
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
        var section = await SendAsync(new CreateSectionCommand(new CreateSectionRequest { Name = "Ground Floor", SortOrder = 1 }));
        var table = await SendAsync(new CreateTableCommand(new CreateTableRequest { Code = "T05", SectionId = section.Value.Id, Capacity = 4 }));
        var category = await SendAsync(new CreateCategoryCommand(new CreateCategoryRequest { Name = "Tiffin", SortOrder = 1 }));
        var tax = await SendAsync(new CreateTaxCommand(new SaveTaxRequest { Name = "GST 5%", Code = "GST5", RatePercent = 5m }));
        var station = await QueryAsync(db => db.PreparationStations.Select(p => p.Id).FirstAsync());

        async Task<MenuItemDto> ItemAsync(string name, decimal price)
        {
            var result = await SendAsync(new CreateMenuItemCommand(new CreateMenuItemRequest
            {
                CategoryId = category.Value.Id, Name = name, Price = price, TaxId = tax.Value.Id, PreparationStationId = station,
            }));
            result.IsSuccess.Should().BeTrue(result.Error?.Message);
            return result.Value;
        }

        var idli = await ItemAsync("Idli", 20m);
        var naan = await ItemAsync("Butter Naan", 50m);
        var waiter = await CreateUserAsync("waiterstock", "secret1", Roles.Waiter);
        CurrentUser.SignIn(waiter.Id, "waiterstock", Roles.Waiter);
        return new Setup(table.Value.Id, idli, naan);
    }

    private async Task SetStockAsync(MenuItemDto item, StockTrackingMode mode, int? quantity)
    {
        var result = await SendAsAdminAsync(new SetMenuItemStockCommand(item.Id, new SetStockRequest { Mode = mode, Quantity = quantity ?? 0 }));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
    }

    private async Task<MenuItemDto> ItemAsync(MenuItemDto item) => (await SendAsAdminAsync(new GetMenuItemQuery(item.Id))).Value;

    private static OrderItemInput Line(MenuItemDto item, int quantity) => new() { MenuItemId = item.Id, Quantity = quantity };

    private Task<Result<OrderDetailDto>> CreateAsync(Setup s, bool submit, params OrderItemInput[] items) =>
        SendAsync(new CreateOrderCommand(new CreateOrderRequest { TableId = s.TableId, GuestCount = 2, Items = items, Submit = submit }));

    [Fact]
    public async Task ADraftOrder_TakesNoStock_UntilItIsSubmittedToTheKitchen_AndThenTakesItExactlyOnce()
    {
        var s = await SetupAsync();
        await SetStockAsync(s.Idli, StockTrackingMode.Exact, 10);

        var draft = await CreateAsync(s, submit: false, Line(s.Idli, 4));
        draft.IsSuccess.Should().BeTrue(draft.Error?.Message);
        (await ItemAsync(s.Idli)).StockRemaining.Should().Be(10, "a draft is not with the kitchen");

        var submitted = await SendAsync(new SubmitOrderCommand(draft.Value.Id));
        submitted.IsSuccess.Should().BeTrue(submitted.Error?.Message);
        (await ItemAsync(s.Idli)).StockRemaining.Should().Be(6);

        var again = await SendAsync(new SubmitOrderCommand(draft.Value.Id));
        again.IsSuccess.Should().BeFalse("an order already with the kitchen cannot be submitted twice");
        (await ItemAsync(s.Idli)).StockRemaining.Should().Be(6, "a repeated submit never takes stock a second time");
    }

    [Fact]
    public async Task AppendingItems_TakesStockOnlyForTheNewQuantity()
    {
        var s = await SetupAsync();
        await SetStockAsync(s.Idli, StockTrackingMode.Exact, 10);
        var order = await CreateAsync(s, submit: true, Line(s.Idli, 3));
        (await ItemAsync(s.Idli)).StockRemaining.Should().Be(7);

        var append = await SendAsync(new AppendOrderItemsCommand(order.Value.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Idli, 2) } }));

        append.IsSuccess.Should().BeTrue(append.Error?.Message);
        (await ItemAsync(s.Idli)).StockRemaining.Should().Be(5, "3 + 2 taken, not 3 + 5");
    }

    [Fact]
    public async Task ApproximateStock_NeverRefusesAnOrder_StopsAtZero_AndThenSwitchesTheItemOff()
    {
        var s = await SetupAsync();
        await SetStockAsync(s.Idli, StockTrackingMode.Approximate, 3);

        var order = await CreateAsync(s, submit: true, Line(s.Idli, 5));

        order.IsSuccess.Should().BeTrue("approximate counts are guidance: the kitchen decides, the order is not refused");
        var item = await ItemAsync(s.Idli);
        item.StockRemaining.Should().Be(0, "the count stops at zero, it never goes negative");
        item.IsAvailable.Should().BeFalse("at zero the item leaves every captain's menu");
        var after = await CreateAsync(s, submit: true, Line(s.Idli, 1));
        after.IsSuccess.Should().BeFalse("a sold-out item cannot be ordered");
    }

    [Fact]
    public async Task AnItemWithoutStockTracking_NeverChangesACount_NorWritesALedgerRow()
    {
        var s = await SetupAsync();

        var order = await CreateAsync(s, submit: true, Line(s.Naan, 7));

        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        (await ItemAsync(s.Naan)).StockRemaining.Should().BeNull();
        (await QueryAsync(db => db.StockMovements.CountAsync(m => m.MenuItemId == s.Naan.Id))).Should().Be(0);
    }

    [Fact]
    public async Task CancellingOneLine_PutsBackOnlyThatLinesQuantity()
    {
        var s = await SetupAsync();
        await SetStockAsync(s.Idli, StockTrackingMode.Exact, 10);
        await SetStockAsync(s.Naan, StockTrackingMode.Exact, 10);
        var order = await CreateAsync(s, submit: true, Line(s.Idli, 4), Line(s.Naan, 3));
        order.IsSuccess.Should().BeTrue(order.Error?.Message);
        var naanLine = order.Value.Items.Single(i => i.MenuItemId == s.Naan.Id);

        var cancel = await SendAsync(new CancelOrderItemCommand(order.Value.Id, naanLine.Id, new CancelOrderItemRequest { Reason = "Guest changed mind" }));

        cancel.IsSuccess.Should().BeTrue(cancel.Error?.Message);
        (await ItemAsync(s.Naan)).StockRemaining.Should().Be(10, "the cancelled line goes back");
        (await ItemAsync(s.Idli)).StockRemaining.Should().Be(6, "the other line stays with the kitchen");
    }

    [Fact]
    public async Task ARefill_BringsASoldOutItemBackOnSale_AndTurningTrackingOffNeedsTheAvailabilitySwitch()
    {
        var s = await SetupAsync();
        await SetStockAsync(s.Idli, StockTrackingMode.Exact, 2);
        var first = await CreateAsync(s, submit: true, Line(s.Idli, 2));
        first.IsSuccess.Should().BeTrue(first.Error?.Message);
        (await ItemAsync(s.Idli)).IsAvailable.Should().BeFalse("sold out");

        await SetStockAsync(s.Idli, StockTrackingMode.Exact, 5);
        var refilled = await ItemAsync(s.Idli);
        refilled.StockRemaining.Should().Be(5);
        refilled.IsAvailable.Should().BeTrue("the kitchen refilled it");

        var more = await SendAsync(new AppendOrderItemsCommand(first.Value.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Idli, 5) } }));
        more.IsSuccess.Should().BeTrue(more.Error?.Message);
        (await ItemAsync(s.Idli)).IsAvailable.Should().BeFalse("sold out again");
        await SetStockAsync(s.Idli, StockTrackingMode.None, null);
        (await ItemAsync(s.Idli)).IsAvailable.Should().BeFalse("turning tracking off does not silently re-open a sold-out dish: availability is the kitchen's own switch");
        (await SendAsAdminAsync(new SetMenuItemAvailabilityCommand(s.Idli.Id, new SetAvailabilityRequest { IsAvailable = true }))).IsSuccess.Should().BeTrue();
        var big = await SendAsync(new AppendOrderItemsCommand(first.Value.Id, new AppendOrderItemsRequest { Items = new[] { Line(s.Idli, 50) } }));
        big.IsSuccess.Should().BeTrue(big.Error?.Message);
        (await ItemAsync(s.Idli)).IsAvailable.Should().BeTrue("with no count the dish stays on sale however much is ordered");
    }
}
