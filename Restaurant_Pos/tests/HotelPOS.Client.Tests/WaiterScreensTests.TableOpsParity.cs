using System.Net;
using System.Text.Json;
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

// Client UAT 2026-12-16 (Android): Merge table was missing for a dine-in order opened from Quick Action or My orders (orders/{id}) but present
// from Tables (tables/{id}). The page decided from the route (OrderId is null) and sent the route Id (0 on orders/{id}) to the merge API.
// Now the same loaded order offers the same operations from every entry, and every operation names the order's own (primary) table.
public sealed partial class WaiterScreensTests
{
    private const int T01 = 5, T02 = 6;

    private static ChairDto T01Chair(int n, ChairStatus status = ChairStatus.Occupied, int? orderId = 21, string? letter = "A") =>
        new() { Id = 40 + n, TableId = T01, TableCode = "T01", Number = n, Status = status, BillLetter = letter, ActiveOrderId = orderId };

    private static ChairDto T02Chair(int n, ChairStatus status = ChairStatus.Free) =>
        new() { Id = 60 + n, TableId = T02, TableCode = "T02", Number = n, Status = status };

    private static OrderDetailDto Draft21(int guests = 4, IEnumerable<int>? extraChairIds = null, OrderStatus status = OrderStatus.Draft, int? tableId = T01) => new()
    {
        Id = 21, OrderNumber = 1021, TableId = tableId, TableCode = tableId is null ? null : "T01", BillLetter = tableId is null ? null : "A",
        OrderType = tableId is null ? OrderType.Takeaway : OrderType.DineIn, Status = status, CanModify = status is not (OrderStatus.Paid or OrderStatus.Completed),
        WaiterId = Me, WaiterName = "Arun", RowVersion = "RV0", GuestCount = guests,
        Chairs = tableId is null
            ? Array.Empty<OrderChairDto>()
            : Enumerable.Range(1, 4).Select(n => new OrderChairDto { ChairId = 40 + n, ChairNumber = n, TableId = T01, TableCode = "T01", IsActive = true })
                .Concat((extraChairIds ?? Array.Empty<int>()).Select(id => new OrderChairDto { ChairId = id, ChairNumber = id - 60, TableId = T02, TableCode = "T02", IsActive = true }))
                .ToList(),
    };

    // T01 (4 chairs, all locked by held order #1021 Bill A, nothing sent yet), T02 (6 free chairs) free until POST api/tables/5/merge joins it.
    private sealed class MergeFloor
    {
        public bool Merged { get; set; }
        public bool SharedWithBillB { get; init; }
        public OrderDetailDto Order { get; set; } = Draft21();

        public TableDto Table01 => new()
        {
            Id = T01, Code = "T01", SectionName = "Ground Floor", Capacity = 4, Status = TableStatus.Occupied, GuestCount = 4, IsActive = true, RowVersion = "TRV",
            CurrentOrderId = SharedWithBillB ? null : 21,
            Chairs = SharedWithBillB
                ? new[] { T01Chair(1), T01Chair(2), T01Chair(3, ChairStatus.Occupied, 22, "B"), T01Chair(4, ChairStatus.Free, null, null) }
                : Enumerable.Range(1, 4).Select(n => T01Chair(n)).ToArray(),
            BillLetters = SharedWithBillB
                ? new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 21, OrderNumber = 1021, ChairNumbers = new[] { 1, 2 } }, new BillLetterDto { Letter = "B", State = BillLetterState.Locked, ChairNumbers = new[] { 3 } } }
                : new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 21, OrderNumber = 1021, ChairNumbers = new[] { 1, 2, 3, 4 } } },
            MergedTableIds = Merged ? new[] { T02 } : Array.Empty<int>(),
            MergedTableCodes = Merged ? new[] { "T02" } : Array.Empty<string>(),
        };

        public TableDto Table02 => new()
        {
            Id = T02, Code = "T02", SectionName = "Ground Floor", Capacity = 6, IsActive = true, RowVersion = "TRV2",
            Status = Merged ? TableStatus.Occupied : TableStatus.Available,
            MergedIntoTableId = Merged ? T01 : null, MergedIntoTableCode = Merged ? "T01" : null,
            Chairs = Enumerable.Range(1, 6).Select(n => T02Chair(n, Order.Chairs.Any(c => c.ChairId == 60 + n) ? ChairStatus.Occupied : ChairStatus.Free)).ToArray(),
        };

        public RouteHandler Handler(Func<HttpRequestMessage, HttpResponseMessage?>? raw = null) => new()
        {
            Raw = raw,
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => new TableDetailDto { Table = Table01 },
                ("GET", "/api/tables/6") => new TableDetailDto { Table = Table02 },
                ("GET", "/api/orders/21") => Order,
                ("GET", "/api/tables") => new TableMapDto
                {
                    ServerTimeUtc = DateTime.UtcNow,
                    Sections = new[]
                    {
                        new TableMapSectionDto
                        {
                            Id = 1, Name = "Ground Floor", IsActive = true, SortOrder = 1,
                            Tables = new[] { Table01, Table02, new TableDto { Id = 7, Code = "T03", Capacity = 2, IsActive = true, Status = TableStatus.Preparing } },
                        },
                    },
                },
                ("POST", "/api/tables/5/merge") => Merge(),
                ("POST", "/api/orders/21/chairs/change") => AddGuests(r),
                _ => null,
            },
        };

        private TableDto Merge()
        {
            Merged = true;
            return Table01;
        }

        private OrderDetailDto AddGuests(HttpRequestMessage r)
        {
            var body = JsonSerializer.Deserialize<ChangeOrderChairsRequest>(r.Content!.ReadAsStringAsync().GetAwaiter().GetResult(), PosJson.Options)!;
            Order = Draft21(body.GuestCount ?? Order.GuestCount, body.AddChairIds);
            return Order;
        }
    }

    // The entries of the client's list: Tables → table, My orders / Home → order (orders/{id}), and the order builder's Merge / Add guests link.
    public enum Entry { Tables, MyOrders, BuilderLink }

    private IRenderedComponent<TableDetailsPage> RenderEntry(Entry entry, string? startAction = null)
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        switch (entry)
        {
            case Entry.Tables:
                nav.NavigateTo("tables/5");
                return RenderComponent<TableDetailsPage>(p => p.Add(x => x.Id, T01));
            case Entry.MyOrders:
                nav.NavigateTo("orders/21");
                return RenderComponent<TableDetailsPage>(p => p.Add(x => x.OrderId, 21));
            default:
                nav.NavigateTo($"orders/21?do={startAction ?? "merge"}");
                return RenderComponent<TableDetailsPage>(p => p.Add(x => x.OrderId, 21));
        }
    }

    private static string[] OpsKeys(IRenderedComponent<TableDetailsPage> page) =>
        page.FindAll("[data-testid=action-list] [data-action]").Select(b => b.GetAttribute("data-action")!).ToArray();

    private static async Task SettleAsync(IRenderedComponent<TableDetailsPage> page)
    {
        page.WaitForAssertion(() => page.FindAll(".detail-card").Should().ContainSingle());
        await Task.Delay(300);
    }

    [Fact]
    public async Task SameDraftOrder_OffersTheSameTableOperations_FromTables_AndFromMyOrders()
    {
        var floor = new MergeFloor();
        AddPageServices(await WaiterAsync(), floor.Handler());

        var viaTables = RenderEntry(Entry.Tables);
        await SettleAsync(viaTables);
        var viaOrder = RenderEntry(Entry.MyOrders);
        await SettleAsync(viaOrder);

        var keys = OpsKeys(viaTables);
        keys.Should().Contain(new[] { "add-items", "merge", "change-seats", "release-chair" }, "a held dine-in order (chairs locked, no KOT yet) can be merged before any food");
        OpsKeys(viaOrder).Should().Equal(keys, "the same order offers the same operations however it was opened");
        viaOrder.Find("[data-testid=party-summary]").TextContent.Should().Be(viaTables.Find("[data-testid=party-summary]").TextContent);
        viaOrder.Find("[data-testid=party-summary]").TextContent.Should().Contain("T01").And.Contain("Bill A").And.Contain("#1021").And.Contain("4 guests");
        await StopRealtimeAsync();
    }

    [Theory]
    [InlineData(Entry.Tables)]
    [InlineData(Entry.MyOrders)]
    [InlineData(Entry.BuilderLink)]
    public async Task MergeTable_SendsTheOrdersOwnTableId_FromEveryEntry(Entry entry)
    {
        var floor = new MergeFloor();
        var handler = floor.Handler();
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderEntry(entry);
        await SettleAsync(page);

        if (entry != Entry.BuilderLink)
        {
            await page.InvokeAsync(() => page.Find("[data-action=merge]").Click());
        }

        page.WaitForAssertion(() => page.FindAll("[data-testid=merge-candidate]").Select(c => c.GetAttribute("data-table-id")).Should().Equal("6"));
        await page.InvokeAsync(() => page.Find("[data-testid=merge-candidate]").Click());
        await page.InvokeAsync(() => page.Find("[data-testid=confirm-merge]").Click());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/tables/5/merge"));
        handler.Calls.Should().NotContain(c => c.StartsWith("POST /api/tables/0/", StringComparison.Ordinal), "the route Id of orders/{id} is never a table");
        JsonSerializer.Deserialize<MergeTablesRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/tables/5/merge")], PosJson.Options)!.CompanionTableId.Should().Be(T02);
        handler.Calls.Should().NotContain(c => c.StartsWith("POST /api/orders", StringComparison.Ordinal), "a merge never creates an order or a bill");
        page.WaitForAssertion(() => page.Find("[data-testid=party-summary]").TextContent.Should().Contain("T01 + T02").And.Contain("Bill A").And.Contain("4 of 10 chairs allocated"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task QuickActionDraft_MergeT02_ThenAddSixGuestsToBillA_OneOrderOfTenGuests()
    {
        var floor = new MergeFloor();
        var handler = floor.Handler();
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderEntry(Entry.BuilderLink, "merge");
        await SettleAsync(page);

        page.WaitForAssertion(() => page.FindAll("[data-testid=merge-candidate]").Should().ContainSingle());
        await page.InvokeAsync(() => page.Find("[data-testid=merge-candidate]").Click());
        await page.InvokeAsync(() => page.Find("[data-testid=confirm-merge]").Click());
        page.WaitForAssertion(() => OpsKeys(page).Should().Contain("add-guests"));
        page.Find("[data-action=add-guests]").TextContent.Should().Contain("Add guests to Bill A");
        OpsKeys(page).Should().Contain("unmerge:6", "a merge made from the order can be taken back from the order");

        await page.InvokeAsync(() => page.Find("[data-action=add-guests]").Click());
        for (var i = 0; i < 6; i++)
        {
            await page.InvokeAsync(() => page.FindAll("[data-testid=add-guests-chair]").First(c => c.GetAttribute("data-chair-state") == "Free" && c.GetAttribute("aria-pressed") != "true").Click());
        }

        page.Find("[data-testid=add-guests-summary]").TextContent.Should().Contain("4 guests + 6 = 10 guests on one bill");
        await page.InvokeAsync(() => page.Find("[data-testid=confirm-add-guests]").Click());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/21/chairs/change"));
        var body = JsonSerializer.Deserialize<ChangeOrderChairsRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/orders/21/chairs/change")], PosJson.Options)!;
        body.AddChairIds.Should().BeEquivalentTo(new[] { 61, 62, 63, 64, 65, 66 }, "each physical chair of T02 once");
        body.GuestCount.Should().Be(10);
        handler.Calls.Should().NotContain(c => c.StartsWith("POST /api/orders", StringComparison.Ordinal) && c != "POST /api/orders/21/chairs/change", "the guests join Bill A; no new order");
        page.WaitForAssertion(() => page.Find("[data-testid=party-summary]").TextContent.Should().Contain("T01 + T02").And.Contain("Bill A").And.Contain("#1021").And.Contain("10 guests").And.Contain("10 of 10 chairs allocated"));
        OpsKeys(page).Should().Contain("add-items", "Continue order goes back to the same held order");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task SharedTable_BillAFromMyOrders_OffersMerge_ForThatTable_AndKeepsBillA()
    {
        var floor = new MergeFloor { SharedWithBillB = true };
        floor.Order = Draft21(2) with { Chairs = Draft21().Chairs.Take(2).ToList() };
        var handler = floor.Handler();
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderEntry(Entry.MyOrders);
        await SettleAsync(page);

        page.Find("[data-testid=party-summary]").TextContent.Should().Contain("Bill A").And.Contain("#1021");
        page.Find("[data-action=add-guests]").TextContent.Should().Contain("Bill A", "the exact group opened, not the table's other bill");
        await page.InvokeAsync(() => page.Find("[data-action=add-guests]").Click());
        var chairs = page.FindAll("[data-testid=add-guests-chair]");
        chairs.Single(c => c.GetAttribute("data-chair-state") == ChairStatus.Occupied.ToString() || c.TextContent.Contains("Bill B")).HasAttribute("disabled")
            .Should().BeTrue("Bill B's chair is never offered to Bill A");
        await StopRealtimeAsync();
    }

    [Theory]
    [InlineData(OrderStatus.BillRequested)]
    [InlineData(OrderStatus.Paid)]
    public async Task NoMergeOrAddGuests_OnceTheOrderIsAtTheBill_FromAnyEntry(OrderStatus status)
    {
        var floor = new MergeFloor();
        floor.Order = Draft21(status: status) with { CanModify = false };
        AddPageServices(await WaiterAsync(), floor.Handler());
        var viaOrder = RenderEntry(Entry.MyOrders);
        await SettleAsync(viaOrder);

        OpsKeys(viaOrder).Should().NotContain(new[] { "merge", "add-guests", "change-seats", "release-chair" });
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task TakeawayOrder_OffersNoTableOperations()
    {
        var floor = new MergeFloor { Order = Draft21(status: OrderStatus.Preparing, tableId: null) };
        AddPageServices(await WaiterAsync(), floor.Handler());
        var page = RenderComponent<TableDetailsPage>(p => p.Add(x => x.OrderId, 21));
        page.WaitForAssertion(() => page.FindAll("[data-testid=action-list] [data-action]").Should().NotBeEmpty());
        await Task.Delay(300);

        OpsKeys(page).Should().NotContain(new[] { "merge", "add-guests", "change-seats", "unmerge" });
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task MergeWithoutTablesOperate_IsNotOffered_AndTheBuilderLinkSaysSo()
    {
        var floor = new MergeFloor();
        AddPageServices(await WaiterAsync(Permissions.TablesView, Permissions.OrdersCreate), floor.Handler());
        var page = RenderEntry(Entry.BuilderLink, "merge");
        await SettleAsync(page);

        OpsKeys(page).Should().NotContain("merge", "tables.operate is needed, like on the server");
        page.FindAll("[data-testid=merge-candidates]").Should().BeEmpty();
        Services.GetRequiredService<ToastService>().Items.Should().Contain(t => t.Text.Contains("Merge table is not available"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ConcurrentMerge_TheOtherDeviceWon_ShowsTheConflict_AndReloads()
    {
        var floor = new MergeFloor();
        var handler = floor.Handler(r => r.Method.Method == "POST" && r.RequestUri!.AbsolutePath == "/api/tables/5/merge"
            ? new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent("{\"success\":false,\"message\":\"Table T02 is already joined to a table, so it cannot be merged again.\",\"errors\":[{\"code\":\"" + ErrorCodes.TableHasOtherGuests + "\",\"message\":\"Table T02 is already joined to a table, so it cannot be merged again.\"}]}",
                    System.Text.Encoding.UTF8, "application/json"),
            }
            : null);
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderEntry(Entry.MyOrders);
        await SettleAsync(page);

        await page.InvokeAsync(() => page.Find("[data-action=merge]").Click());
        page.WaitForAssertion(() => page.FindAll("[data-testid=merge-candidate]").Should().ContainSingle());
        await page.InvokeAsync(() => page.Find("[data-testid=merge-candidate]").Click());
        var loadsBefore = handler.Calls.Count(c => c == "GET /api/orders/21");
        await page.InvokeAsync(() => page.Find("[data-testid=confirm-merge]").Click());

        page.WaitForAssertion(() => Services.GetRequiredService<ToastService>().Items.Should().Contain(t => t.Text.Contains("already joined")));
        page.WaitForAssertion(() => handler.Calls.Count(c => c == "GET /api/orders/21").Should().BeGreaterThan(loadsBefore, "the page reloads the truth"));
        page.Find("[data-testid=party-summary]").TextContent.Should().NotContain("T02");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task QuickActionBuilder_AfterTheLock_OffersMergeAndAddGuests_ForThatExactOrder()
    {
        var handler = QuickActionHandler();
        var page = await RenderQuickActionBuilderAsync(handler);
        var nav = Services.GetRequiredService<NavigationManager>();
        page.FindAll("[data-testid=order-context-ops]").Should().BeEmpty("no table operations before the server holds the party's chairs");

        await TapChairAsync(page, 1);
        await TapChairAsync(page, 2);
        await page.InvokeAsync(() => page.Find("[data-testid=lock-chairs-btn]").Click());
        page.WaitForAssertion(() => nav.Uri.Should().EndWith("tables/5/order/21/add"));

        page.WaitForAssertion(() => page.Find("[data-testid=order-context-merge]").Should().NotBeNull());
        await page.InvokeAsync(() => page.Find("[data-testid=order-context-merge]").Click());
        nav.Uri.Should().EndWith("orders/21?do=merge", "the order's own id carries its bill letter (Bill A) and table");
        await StopRealtimeAsync();
    }
}
