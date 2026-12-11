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
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

// Client UAT 2026-12-11 (Android): Home → Quick Action → New order → Dine-in → table → chairs → food → Send took the chairs only at Send;
// the builder's Done just folded the picker on the phone. The Tables entry already locked them first (a held order, Submit = false).
// Both entries now use that one workflow: chairs locked on the server before any dish, serving chairs chosen before the first KOT.
public sealed partial class WaiterScreensTests
{
    private static OrderDetailDto HeldOrder21(OrderStatus status = OrderStatus.Draft, string rowVersion = "RV0") => new()
    {
        Id = 21, OrderNumber = 1021, TableId = 5, TableCode = "T04", BillLetter = "A", OrderType = OrderType.DineIn, Status = status, CanModify = true,
        WaiterId = Me, WaiterName = "Arun", RowVersion = rowVersion, GuestCount = 2, ChairNumbers = new[] { 1, 2 },
        Chairs = new[] { 1, 2 }.Select(n => new OrderChairDto { ChairId = 40 + n, ChairNumber = n, TableId = 5, TableCode = "T04", IsActive = true }).ToList(),
    };

    // T04 with four free chairs until POST api/tables/5/orders locks chairs 1 and 2 for held order #1021 (Bill A).
    private static RouteHandler QuickActionHandler(Func<HttpRequestMessage, HttpResponseMessage?>? raw = null)
    {
        var locked = false;
        var handler = new RouteHandler { Raw = raw };
        handler.Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/menu") => Menu,
            ("GET", "/api/tables/5") => new TableDetailDto
            {
                Table = locked
                    ? T04(T04Chair(1, ChairStatus.Occupied, 21, "A"), T04Chair(2, ChairStatus.Occupied, 21, "A"), T04Chair(3, ChairStatus.Free), T04Chair(4, ChairStatus.Free))
                    : T04(T04Chair(1, ChairStatus.Free), T04Chair(2, ChairStatus.Free), T04Chair(3, ChairStatus.Free), T04Chair(4, ChairStatus.Free)),
            },
            ("POST", "/api/tables/5/orders") => Lock(),
            ("GET", "/api/orders/21") => HeldOrder21(),
            ("PUT", "/api/orders/21/items") => HeldOrder21(rowVersion: "RV1"),
            ("POST", "/api/orders/21/submit") => HeldOrder21(OrderStatus.Submitted, "RV2"),
            _ => null,
        };
        return handler;

        OrderDetailDto Lock()
        {
            locked = true;
            return HeldOrder21();
        }
    }

    private async Task<IRenderedComponent<OrderBuilderPage>> RenderQuickActionBuilderAsync(RouteHandler handler)
    {
        AddPageServices(await WaiterAsync(), handler);
        // Home → Quick Action → New order → T04 (TablePickerSheet.RouteFor): the builder of a new party on that table.
        Services.GetRequiredService<NavigationManager>().NavigateTo("tables/5/order");
        var page = RenderComponent<OrderBuilderPage>(p => p.Add(x => x.TableId, 5));
        page.WaitForAssertion(() => page.FindAll("button.item-card").Should().NotBeEmpty());
        await Task.Delay(500);
        return page;
    }

    private static Task TapChairAsync(IRenderedComponent<OrderBuilderPage> page, int number) =>
        page.InvokeAsync(() => page.FindAll("[data-testid=chair-node]").Single(n => n.GetAttribute("data-chair-number") == number.ToString()).Click());

    [Fact]
    public async Task QuickAction_LocksTheChairsOnTheServer_BeforeAnyDish_ThenTheFirstKotServesChair1Only()
    {
        var handler = QuickActionHandler();
        var page = await RenderQuickActionBuilderAsync(handler);
        var nav = Services.GetRequiredService<NavigationManager>();
        var toasts = Services.GetRequiredService<ToastService>();

        await TapChairAsync(page, 1);
        await TapChairAsync(page, 2);
        page.FindAll("[data-testid=chair-picker-done]").Should().BeEmpty("a phone-only Done never stands in for the server lock");
        page.FindAll("[data-testid=order-context]").Should().BeEmpty("the chairs are not shown as the party's before the server confirms");
        page.FindAll("[data-testid=chair-node][data-chair-status=Free]").Should().HaveCount(4);

        // No dish before the lock.
        await AddButterNaanAsync(page);
        toasts.Items.Should().Contain(t => t.Text.Contains("Lock the chairs first"));
        handler.Calls.Should().NotContain(c => c.StartsWith("POST", StringComparison.Ordinal));

        await page.InvokeAsync(() => page.Find("[data-testid=lock-chairs-btn]").Click());

        page.WaitForAssertion(() => nav.Uri.Should().EndWith("tables/5/order/21/add"));
        var lockCall = handler.Calls.FindIndex(c => c == "POST /api/tables/5/orders");
        lockCall.Should().BeGreaterThanOrEqualTo(0);
        var sent = JsonSerializer.Deserialize<CreateTableOrderRequest>(handler.Bodies[lockCall], PosJson.Options)!;
        (sent.Submit, sent.BillLetter, sent.GuestCount).Should().Be((false, "A", 2), "the same held-order lock as the table screen");
        sent.ChairIds.Should().Equal(41, 42);
        page.WaitForAssertion(() => page.Find("[data-testid=order-context-text]").TextContent.Should().Contain("Bill A").And.Contain("Chairs 1, 2").And.Contain("#1021"));

        // Serving chairs before any KOT: chair 1 only.
        await page.InvokeAsync(() => page.Find("[data-testid=order-context-chairs]").Click());
        page.Find("[data-testid=serving-bar]").Should().NotBeNull("serving chairs are offered on the held order, before the first KOT");
        await TapChairAsync(page, 1);
        await page.InvokeAsync(() => page.Find("[data-testid=serving-done]").Click());
        page.Find("[data-testid=order-context-tag]").TextContent.Should().Contain("T04-C1");
        await AddButterNaanAsync(page);
        await page.InvokeAsync(() => page.Find("[data-testid=cart-review]").Click());
        page.Find("[data-testid=cart-line] [data-testid=line-serving]").TextContent.Should().Be("For T04-C1");
        await page.InvokeAsync(() => page.Find("[data-testid=send]").Click());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/21/submit"));
        var replace = JsonSerializer.Deserialize<ReplaceOrderItemsRequest>(handler.Bodies[handler.Calls.IndexOf("PUT /api/orders/21/items")], PosJson.Options)!;
        replace.Items.Should().ContainSingle().Which.ServingChairIds.Should().Equal(new[] { 41 }, "the first KOT is for chair 1, not the whole party");
        handler.Calls.Count(c => c == "POST /api/tables/5/orders").Should().Be(1, "one held order, one bill");
        handler.Calls.Should().NotContain("POST /api/orders", "the order is never created a second time at Send");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task QuickAction_LockAnswerLost_NothingShowsLocked_AndTheRetryReusesTheSameKey()
    {
        var failures = 2; // the first send and the sender's own retry
        var handler = QuickActionHandler(r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/tables/5/orders" && failures-- > 0
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : null);
        var page = await RenderQuickActionBuilderAsync(handler);
        var nav = Services.GetRequiredService<NavigationManager>();

        await TapChairAsync(page, 1);
        await TapChairAsync(page, 2);
        await page.InvokeAsync(() => page.Find("[data-testid=lock-chairs-btn]").Click());

        Services.GetRequiredService<ToastService>().Items.Should().Contain(t => t.Text.Contains("Not confirmed by the server"));
        nav.Uri.Should().EndWith("tables/5/order");
        page.FindAll("[data-testid=order-context]").Should().BeEmpty();
        page.FindAll("[data-testid=chair-node][aria-pressed=true]").Should().HaveCount(2, "the selection stays for the identical retry");

        await page.InvokeAsync(() => page.Find("[data-testid=lock-chairs-btn]").Click());
        page.WaitForAssertion(() => nav.Uri.Should().EndWith("tables/5/order/21/add"));
        var keys = handler.Calls.Select((c, i) => (c, i)).Where(x => x.c == "POST /api/tables/5/orders").Select(x => handler.Keys[x.i]).ToList();
        keys.Should().HaveCount(3).And.OnlyContain(k => k == keys[0] && k.Length > 0, "a retry of the same chairs and bill can never make a second held order");
        await StopRealtimeAsync();
    }

    // An unsent dish kept on the phone by an older version (chairs picked, never locked) is restored with its chairs picked; Lock chairs
    // moves it onto the held order's builder, and the old new-order draft slot goes (one cart, one bill).
    [Fact]
    public async Task QuickAction_RestoredDraftFromBeforeTheLock_IsCarriedOntoTheHeldOrder()
    {
        var handler = QuickActionHandler();
        AddPageServices(await WaiterAsync(), handler);
        var store = Services.GetRequiredService<DraftStore>();
        await store.SaveAsync(new WebDraft
        {
            Key = Contracts.Drafts.DraftKey.DineInNew(Me, 5, "A"), TableId = 5, BillLetter = "A", ChairIds = new[] { 41, 42 },
            Lines = new[] { new WebDraftLine { MenuItemId = 20, Name = "Butter Naan", UnitPrice = 50m, Quantity = 1 } },
        });
        Services.GetRequiredService<NavigationManager>().NavigateTo("tables/5/order");
        var page = RenderComponent<OrderBuilderPage>(p => p.Add(x => x.TableId, 5));
        page.WaitForAssertion(() => page.Find(".banner.info").TextContent.Should().Contain("restored"));
        await Task.Delay(500);

        page.FindAll("[data-testid=chair-node][aria-pressed=true]").Select(n => n.GetAttribute("data-chair-number")).Should().Equal("1", "2");
        page.FindAll("[data-testid=order-context]").Should().BeEmpty("restored chairs are picked, not locked");
        await page.InvokeAsync(() => page.Find("[data-testid=lock-chairs-btn]").Click());

        page.WaitForAssertion(() => Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("tables/5/order/21/add"));
        page.Find("[data-testid=cart-bar]").TextContent.Should().Contain("1 item");
        page.WaitForAssertion(async () =>
        {
            var held = await store.LoadAsync(Contracts.Drafts.DraftKey.DineInAppend(Me, 5, 21));
            held.Should().NotBeNull();
            held!.Lines.Single().Name.Should().Be("Butter Naan");
            held.EditsHeldOrder.Should().BeTrue("it is sent with the held order (items saved, then Submit)");
        });
        (await store.LoadAsync(Contracts.Drafts.DraftKey.DineInNew(Me, 5, "A"))).Should().BeNull("the phone-only slot moved to the held order");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task QuickAction_PartlySeatedTable_ContinuesExistingBillA_WithoutANewLock()
    {
        var handler = OrderOnChairsHandler();
        var page = await RenderQuickActionBuilderAsync(handler);
        var nav = Services.GetRequiredService<NavigationManager>();

        page.Find("[data-testid=lock-chairs-btn], [data-testid=chair-select-hint]").Should().NotBeNull("chairs 3 and 4 are free for a new party (Bill B)");
        await page.InvokeAsync(() => page.FindAll("[data-testid=bill-letter-btn]").Single(b => b.GetAttribute("data-bill-letter") == "A").Click());

        page.WaitForAssertion(() => nav.Uri.Should().EndWith("tables/5/order/13/add"));
        page.WaitForAssertion(() => page.Find("[data-testid=order-context-text]").TextContent.Should().Be("T04 · Bill A · Chairs 1, 2 · 2 guests · Dine-in · #1013"));
        handler.Calls.Should().NotContain(c => c.StartsWith("POST", StringComparison.Ordinal), "continuing Bill A locks nothing new");
        await StopRealtimeAsync();
    }

    [Fact]
    public void QuickAction_TablePicker_RoutesEveryTableWithFreeChairs_ThroughTheChairLock()
    {
        TableDto Table(int? orderId, params ChairStatus[] chairs) => new()
        {
            Id = 5, Code = "T04", Status = orderId is null ? TableStatus.Available : TableStatus.Preparing, CurrentOrderId = orderId,
            Chairs = chairs.Select((s, i) => new ChairDto { Id = 41 + i, TableId = 5, Number = i + 1, Status = s }).ToList(),
            BillLetters = orderId is null ? Array.Empty<BillLetterDto>() : new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Locked, OrderId = orderId } },
        };

        TablePickerSheet.RouteFor(Table(null, ChairStatus.Free, ChairStatus.Free)).Should().Be("tables/5/order");
        TablePickerSheet.RouteFor(Table(13, ChairStatus.Occupied, ChairStatus.Free)).Should().Be("tables/5/order", "a partly seated table takes Bill B on its free chairs");
        TablePickerSheet.RouteFor(Table(13, ChairStatus.Occupied, ChairStatus.Occupied)).Should().Be("tables/5/order/13/add", "a full table continues its one party");
        TablePickerSheet.RouteFor(new TableDto { Id = 9, Status = TableStatus.Available }).Should().Be("tables/9/order", "a table without chairs keeps the guest-count builder");

        TablePickerSheet.HasFreeChairsForAnotherParty(Table(13, ChairStatus.Occupied, ChairStatus.Free)).Should().BeTrue();
        TablePickerSheet.HasFreeChairsForAnotherParty(Table(13, ChairStatus.Occupied, ChairStatus.Occupied)).Should().BeFalse();
        TablePickerSheet.HasFreeChairsForAnotherParty(Table(null, ChairStatus.Free)).Should().BeFalse("an empty table is already under Available");
    }

    [Fact]
    public void ChairLocking_JoinedTables_NameEveryChairById_AndOneTableUsesItsNumbers()
    {
        var t01 = new TableDto { Id = 1, Code = "T01" };
        ChairDto Chair(int tableId, string code, int number) => new() { Id = tableId * 100 + number, TableId = tableId, TableCode = code, Number = number };

        var joined = ChairLocking.BuildRequest(t01, "A", new[] { Chair(1, "T01", 1), Chair(2, "T02", 1) });
        joined.ChairIds.Should().Equal(101, 201);
        joined.ChairNumbers.Should().BeEmpty("T01-C1 and T02-C1 are two chairs; bare numbers would collide");
        (joined.Submit, joined.GuestCount).Should().Be((false, 2));
        ChairLocking.LockedText(t01, "A", new[] { Chair(1, "T01", 1), Chair(2, "T02", 1) }).Should().Be("Locked chairs T01-C1, T02-C1 - Bill A - Table T01.");

        var single = ChairLocking.BuildRequest(t01, "B", new[] { Chair(1, "T01", 3), Chair(1, "T01", 2) });
        single.ChairNumbers.Should().Equal(2, 3);
        ChairLocking.Signature(1, single).Should().Be(ChairLocking.Signature(1, ChairLocking.BuildRequest(t01, "B", new[] { Chair(1, "T01", 2), Chair(1, "T01", 3) })));
    }
}
