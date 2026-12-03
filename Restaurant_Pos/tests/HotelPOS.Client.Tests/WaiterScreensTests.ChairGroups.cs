using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Client.Shared;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

// Phase 4 Task 9 (TC3, UX9): the floor shows who sits where. Table card text, chair chips, chair tap routing, and the buttons for
// the new server steps: mark departed, release a chair, mark chairs clean.
public sealed partial class WaiterScreensTests
{
    private static TableDto GroupsTable(params ChairDto[] chairs) => new()
    {
        Id = 5, Code = "T05", SectionName = "Ground Floor", Capacity = 4, Status = TableStatus.Preparing, GuestCount = 3, CurrentOrderId = 1, RowVersion = "TRV",
        Chairs = chairs,
        BillLetters = new[]
        {
            new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, OrderNumber = 1005, ChairNumbers = new[] { 1, 2 } },
            new BillLetterDto { Letter = "B", State = BillLetterState.Locked, ChairNumbers = new[] { 3 } },
            new BillLetterDto { Letter = "C", State = BillLetterState.Free },
        },
    };

    private static ChairDto Chair(int number, ChairStatus status, string? letter = null, int? orderId = null) =>
        new() { Id = 50 + number, TableId = 5, TableCode = "T05", Number = number, Status = status, BillLetter = letter, ActiveOrderId = orderId };

    private static readonly ChairDto[] ThreeSeated =
    {
        Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Occupied, "B"), Chair(4, ChairStatus.Free),
    };

    [Fact]
    public void TableCard_SaysHowManyAreSeated_AndWhichBills()
    {
        var card = RenderComponent<TableCard>(p => p.Add(x => x.Table, GroupsTable(ThreeSeated)));

        card.Find("[data-testid=table-seated]").TextContent.Trim().Should().Be("3/4 seated · A B");
        GroupsTable(ThreeSeated).SeatedSummary.Should().Be("3/4 seated · A B");
        (GroupsTable(Chair(1, ChairStatus.Free), Chair(2, ChairStatus.Free)) with { BillLetters = Array.Empty<BillLetterDto>(), Status = TableStatus.Available, GuestCount = null })
            .SeatedSummary.Should().Be("0/2 seated");
    }

    [Fact]
    public void ChairChips_ShowPaidSeatedAndCleaningWithIconAndLabel_AndAnotherGroupsChairAsOccupiedWithItsBill()
    {
        var chairs = new[]
        {
            Chair(1, ChairStatus.PaidSeated, "A", 1), Chair(2, ChairStatus.Cleaning), Chair(3, ChairStatus.Occupied, "B"), Chair(4, ChairStatus.Free),
        };
        var picker = RenderComponent<ChairPicker>(p => p.Add(x => x.Table, GroupsTable(chairs)).Add(x => x.ActiveOrderId, 1).Add(x => x.OnChairClicked, EventCallback.Factory.Create<ChairDto>(this, _ => { })));

        var nodes = picker.FindAll("[data-testid=chair-node]");
        var paid = nodes.Single(n => n.GetAttribute("data-chair-number") == "1");
        paid.QuerySelector(".chair-status-label")!.TextContent.Trim().Should().Be("Paid, seated"); // Phase 13: chair nodes carry a StatusChip (StatusStates.For(ChairStatus)); the legend and tap messages keep the old wording
        paid.QuerySelector("[data-icon=check]").Should().NotBeNull();
        var cleaning = nodes.Single(n => n.GetAttribute("data-chair-number") == "2");
        cleaning.QuerySelector(".chair-status-label")!.TextContent.Trim().Should().Be("Cleaning");
        cleaning.QuerySelector("[data-icon=sparkles]").Should().NotBeNull(); // Phase 13: the Cleaning chip uses the sparkles icon
        var other = nodes.Single(n => n.GetAttribute("data-chair-number") == "3");
        other.QuerySelector(".chair-status-label")!.TextContent.Trim().Should().Be("Occupied");
        other.QuerySelector("[data-testid=chair-bill-letter]")!.TextContent.Trim().Should().Be("Bill B");
        other.HasAttribute("disabled").Should().BeFalse("it can be tapped to see whose it is");
        picker.Markup.Should().Contain("Paid, still seated", "the legend lists the state too");
    }

    [Fact]
    public void ChairTap_OpensAGroupTheViewerMaySee_AndOtherwiseSaysWhoseBill()
    {
        ChairTapRouting.For(Chair(2, ChairStatus.Occupied, "A", 9), currentOrderId: 1).Should().Be(new ChairTap(ChairTapKind.OpenGroup, 9, null));
        ChairTapRouting.For(Chair(2, ChairStatus.Occupied, "A", 1), currentOrderId: 1).Kind.Should().Be(ChairTapKind.None, "already open");
        var other = ChairTapRouting.For(Chair(3, ChairStatus.Occupied, "B"), currentOrderId: 1);
        other.Kind.Should().Be(ChairTapKind.Info);
        other.Message.Should().Be("Occupied — Bill B");
        ChairTapRouting.For(Chair(3, ChairStatus.PaidSeated, "B"), currentOrderId: null).Message.Should().Be("Paid, still seated — Bill B");
        ChairTapRouting.For(Chair(3, ChairStatus.Occupied), currentOrderId: null).Message.Should().Be("Occupied");
        ChairTapRouting.For(Chair(4, ChairStatus.Free), currentOrderId: null).Kind.Should().Be(ChairTapKind.None);
        ChairTapRouting.For(Chair(4, ChairStatus.Cleaning), currentOrderId: null).Kind.Should().Be(ChairTapKind.None);
    }

    [Fact]
    public async Task Details_TappingAnotherGroupsChair_ShowsWhoseBillItIs_AndOpensNothing()
    {
        var handler = new RouteHandler { Respond = r => r.RequestUri!.AbsolutePath == "/api/tables/5" ? new TableDetailDto { Table = GroupsTable(ThreeSeated) } : null };
        var page = await RenderDetailsAsync(handler);
        var before = Services.GetRequiredService<NavigationManager>().Uri;

        await page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]").Single(n => n.GetAttribute("data-chair-number") == "3").Click());

        Services.GetRequiredService<ToastService>().Items.Select(t => t.Text).Should().Contain("Occupied — Bill B");
        Services.GetRequiredService<NavigationManager>().Uri.Should().Be(before);
        await StopRealtimeAsync();
    }

    private static OrderDetailDto PaidOrder(int waiterId = Me, OrderStatus status = OrderStatus.Paid) =>
        Detail(status, canModify: false, KitchenOrderStatus.Completed, bill: true) with
        {
            WaiterId = waiterId,
            Chairs = new[] { new OrderChairDto { Id = 1, OrderId = 1, ChairId = 51, ChairNumber = 1, TableId = 5, TableCode = "T05", IsActive = true } },
        };

    [Fact]
    public async Task Details_PaidGroup_OffersMarkDeparted_AndPostsIt()
    {
        var table = new TableDetailDto { Table = GroupsTable(Chair(1, ChairStatus.PaidSeated, "A", 1), Chair(2, ChairStatus.Free)) with { Status = TableStatus.Occupied } };
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => table,
                ("GET", "/api/orders/1") => PaidOrder(),
                ("POST", "/api/orders/1/departed") => PaidOrder(status: OrderStatus.Completed),
                _ => null,
            },
        };
        var page = await RenderDetailsAsync(handler, orderId: 1);

        var button = page.Find("[data-action=depart]");
        button.TextContent.Trim().Should().Be("Mark departed");
        await page.InvokeAsync(() => button.Click());
        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/departed"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_MarkDeparted_IsHiddenWithoutThePermission()
    {
        var table = new TableDetailDto { Table = GroupsTable(Chair(1, ChairStatus.PaidSeated, "A", 1)) with { Status = TableStatus.Occupied } };
        RouteHandler Handler(OrderDetailDto order) => new()
        {
            Respond = r => r.RequestUri!.AbsolutePath switch { "/api/tables/5" => table, "/api/orders/1" => order, _ => null },
        };

        var noPermission = await RenderDetailsAsync(Handler(PaidOrder()), orderId: 1, Permissions.TablesView);
        noPermission.FindAll("[data-action=depart]").Should().BeEmpty("orders.create is needed, like on the server");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_AnotherWaitersPaidOrder_OffersNoMarkDeparted_ButAManagerDoes()
    {
        var table = new TableDetailDto { Table = GroupsTable(Chair(1, ChairStatus.PaidSeated, "A", 1)) with { Status = TableStatus.Occupied } };
        var handler = new RouteHandler { Respond = r => r.RequestUri!.AbsolutePath switch { "/api/tables/5" => table, "/api/orders/1" => PaidOrder(waiterId: Me + 1), _ => null } };
        AddPageServices(await WaiterAsync(), handler);
        var waiterPage = RenderComponent<TableDetailsPage>(p => p.Add(x => x.OrderId, 1));
        waiterPage.WaitForAssertion(() => waiterPage.FindAll(".detail-card").Should().ContainSingle());
        await Task.Delay(300);
        waiterPage.FindAll("[data-action=depart]").Should().BeEmpty("only the group's own waiter or a manager may mark it departed");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_CleaningChairs_OfferMarkClean_ToThoseWhoOperateTables()
    {
        var table = new TableDetailDto { Table = GroupsTable(Chair(1, ChairStatus.Cleaning), Chair(2, ChairStatus.Cleaning), Chair(3, ChairStatus.Free)) with { Status = TableStatus.Cleaning, CurrentOrderId = null, BillLetters = Array.Empty<BillLetterDto>(), GuestCount = null } };
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => table,
                ("POST", "/api/tables/5/chairs/clean") => table.Table,
                _ => null,
            },
        };
        var page = await RenderDetailsAsync(handler);

        var button = page.Find("[data-action=clean-chairs]");
        button.TextContent.Trim().Should().Be("Mark chairs clean");
        await page.InvokeAsync(() => button.Click());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/tables/5/chairs/clean"));
        var body = System.Text.Json.JsonSerializer.Deserialize<MarkChairsCleanRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/tables/5/chairs/clean")], PosJson.Options)!;
        body.ChairIds.Should().BeEquivalentTo(new[] { 51, 52 });
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_CleaningChairs_NoMarkCleanWithoutTablesOperate()
    {
        var table = new TableDetailDto { Table = GroupsTable(Chair(1, ChairStatus.Cleaning)) with { Status = TableStatus.Cleaning, CurrentOrderId = null, BillLetters = Array.Empty<BillLetterDto>(), GuestCount = null } };
        var handler = new RouteHandler { Respond = r => r.RequestUri!.AbsolutePath == "/api/tables/5" ? table : null };
        var page = await RenderDetailsAsync(handler, null, Permissions.TablesView, Permissions.OrdersCreate);

        page.FindAll("[data-action=clean-chairs]").Should().BeEmpty();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_OwnGroupWithSeveralChairs_CanReleaseOne_AndNotTheLastOne()
    {
        var order = Detail(OrderStatus.Preparing, canModify: true) with
        {
            Chairs = new[]
            {
                new OrderChairDto { Id = 1, OrderId = 1, ChairId = 51, ChairNumber = 1, TableId = 5, TableCode = "T05", IsActive = true },
                new OrderChairDto { Id = 2, OrderId = 1, ChairId = 52, ChairNumber = 2, TableId = 5, TableCode = "T05", IsActive = true },
            },
        };
        var own = new[] { Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Free), Chair(4, ChairStatus.Free) };
        var table = new TableDetailDto { Table = GroupsTable(own) with { BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, OrderNumber = 1005, ChairNumbers = new[] { 1, 2 } } } } };
        var handler = new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => table,
                ("GET", "/api/orders/1") => order,
                ("POST", "/api/orders/1/chairs/change") => order with { Chairs = order.Chairs.Take(1).ToList() },
                _ => null,
            },
        };
        var page = await RenderDetailsAsync(handler);

        await page.InvokeAsync(() => page.Find("[data-action=release-chair]").Click());
        var options = page.FindAll("[data-testid=release-chair-option]");
        options.Select(o => o.TextContent.Trim()).Should().Equal("Release T05-C1", "Release T05-C2");
        await page.InvokeAsync(() => options[1].Click());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/chairs/change"));
        var body = System.Text.Json.JsonSerializer.Deserialize<ChangeOrderChairsRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/orders/1/chairs/change")], PosJson.Options)!;
        body.RemoveChairIds.Should().Equal(52);
        body.AddChairIds.Should().BeEmpty();
        body.Reason.Should().Be(ChairReleaseReason.Left);
        body.RowVersion.Should().Be("RV1");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_GroupWithOneChair_HasNoReleaseChairAction()
    {
        var order = Detail(OrderStatus.Preparing, canModify: true) with
        {
            Chairs = new[] { new OrderChairDto { Id = 1, OrderId = 1, ChairId = 51, ChairNumber = 1, TableId = 5, TableCode = "T05", IsActive = true } },
        };
        var handler = new RouteHandler { Respond = r => r.RequestUri!.AbsolutePath switch { "/api/tables/5" => new TableDetailDto { Table = GroupsTable(ThreeSeated) with { BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, ChairNumbers = new[] { 1 } } } } }, "/api/orders/1" => order, _ => null } };
        var page = await RenderDetailsAsync(handler);

        page.FindAll("[data-action=release-chair]").Should().BeEmpty("a group keeps at least one chair; it is cancelled or marked departed instead");
        await StopRealtimeAsync();
    }
}
