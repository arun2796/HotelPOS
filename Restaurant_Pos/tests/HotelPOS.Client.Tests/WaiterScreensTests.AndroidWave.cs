using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

// Phases 8, 11, 12, 15 (Android): the buttons follow the server's capabilities, a started dish needs a manager, Restock / Waste is the
// supervisor's choice for food not yet started, and "Change seats" moves a whole party (release reason Moved).
public sealed partial class WaiterScreensTests
{
    private static CapabilitiesDto Caps(params string[] actions) => new() { EntityType = "order", EntityId = 1, Actions = actions };

    private static string[] ActionKeys(IRenderedComponent<TableDetailsPage> page) =>
        page.FindAll("[data-testid=action-list] [data-action]").Select(b => b.GetAttribute("data-action")!).ToArray();

    private static HttpResponseMessage Refusal(string code) => new(HttpStatusCode.UnprocessableEntity)
    {
        Content = JsonContent.Create(ApiResponse.Fail("refused", new[] { new ApiError(code, "refused") }), options: PosJson.Options),
    };

    // The value of a property of a JSON body, whatever its casing; null when absent.
    private static string? JsonProp(string body, string name)
    {
        using var doc = JsonDocument.Parse(body);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind != JsonValueKind.Null)
            {
                return p.Value.ToString();
            }
        }

        return null;
    }

    // The server fills DisplayName (what staff read); the shared Detail() fixture only has ItemName.
    private static OrderDetailDto Named(OrderDetailDto order) => order with { Items = order.Items.Select(i => i with { DisplayName = i.ItemName }).ToList() };

    private RouteHandler OrderWith(OrderDetailDto order, CapabilitiesDto? caps, TableStatus table = TableStatus.Occupied) => new()
    {
        Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/api/tables/5") => Table5(table, 1),
            ("GET", "/api/orders/1") => order,
            ("GET", "/api/orders/1/capabilities") => caps,
            ("POST", "/api/orders/1/chairs/change") => order,
            _ => null,
        },
    };

    // ---- capabilities decide the buttons (Phase 12, SEC-008) -------------------------------------------------------------------

    [Fact]
    public async Task Details_ServerCapabilities_DecideTheActionList_NotTheLocalRule()
    {
        // Locally a Ready order offers add-items, serve, request-bill, merge and cancel; the server grants only "serve".
        var handler = OrderWith(Detail(OrderStatus.Ready, true, KitchenOrderStatus.Ready), Caps(OrderActions.Serve));
        var page = await RenderDetailsAsync(handler);

        // "merge" is the table-level action (tables.operate), not an order capability, so it stays.
        ActionKeys(page).Should().Equal("serve", "merge");
        handler.Calls.Should().Contain("GET /api/orders/1/capabilities");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_NoCapabilities_HidesEveryOrderButton_EvenForTheOrdersOwnWaiter()
    {
        var page = await RenderDetailsAsync(OrderWith(Detail(OrderStatus.Ready, true, KitchenOrderStatus.Ready), Caps()));

        ActionKeys(page).Should().Equal("merge"); // the table-level merge stays; every order action is gone
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_AnOlderServerWithoutTheEndpoint_FallsBackToTheLocalRule()
    {
        var page = await RenderDetailsAsync(OrderWith(Detail(OrderStatus.Ready, true, KitchenOrderStatus.Ready), caps: null));

        ActionKeys(page).Should().Equal("add-items", "serve", "request-bill", "merge", "cancel");
        await StopRealtimeAsync();
    }

    [Theory]
    [InlineData(true, "withdraw-bill")]
    [InlineData(false, "")]
    public async Task Details_BillRequested_WithdrawFollowsTheCapability(bool granted, string expected)
    {
        var caps = granted ? Caps(OrderActions.WithdrawBill) : Caps();
        var page = await RenderDetailsAsync(OrderWith(Detail(OrderStatus.BillRequested, false, KitchenOrderStatus.Completed, bill: true), caps));

        ActionKeys(page).Should().Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries));
        await StopRealtimeAsync();
    }

    [Theory]
    [InlineData(true, "add-supplemental")]
    [InlineData(false, "")]
    public async Task Details_PaidOrder_SupplementalFollowsTheCapability(bool granted, string expected)
    {
        var caps = granted ? Caps(OrderActions.AddSupplemental) : Caps();
        var page = await RenderDetailsAsync(OrderWith(Detail(OrderStatus.Paid, false, KitchenOrderStatus.Completed, bill: true), caps));

        ActionKeys(page).Should().Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Details_Withdraw_AsksForAReason_ThenPostsIt()
    {
        var order = Detail(OrderStatus.BillRequested, false, KitchenOrderStatus.Completed, bill: true);
        var handler = OrderWith(order, Caps(OrderActions.WithdrawBill));
        var original = handler.Respond;
        handler.Respond = r => r.RequestUri!.AbsolutePath == "/api/orders/1/withdraw-bill" ? order : original(r);
        var page = await RenderDetailsAsync(handler);

        await page.InvokeAsync(() => page.Find("[data-action=withdraw-bill]").Click());
        page.Find("[data-testid=confirm-withdraw]").HasAttribute("disabled").Should().BeTrue("a reason is required");
        page.Find("[data-testid=withdraw-reason]").Change("guest orders dessert");
        await page.Find("[data-testid=confirm-withdraw]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => handler.Calls.Should().Contain(c => c.StartsWith("POST /api/orders/1/withdraw", StringComparison.Ordinal)));
        var i = handler.Calls.FindIndex(c => c.StartsWith("POST /api/orders/1/withdraw", StringComparison.Ordinal));
        JsonProp(handler.Bodies[i], "reason").Should().Be("guest orders dessert");
        await StopRealtimeAsync();
    }

    // ---- amend of a started dish needs a manager (Phase 8 / 12) ------------------------------------------------------------------

    private async Task<IRenderedComponent<TableDetailsPage>> OpenAmendSheetAsync(RouteHandler handler)
    {
        var page = await RenderDetailsAsync(handler);
        await page.InvokeAsync(() => page.FindAll(".tabs .tab").Single(t => t.TextContent.Contains("Items")).Click());
        await page.InvokeAsync(() => page.Find("[data-testid=amend-line]").Click());
        page.FindAll("[data-testid=confirm-amend]").Should().ContainSingle();
        return page;
    }

    [Fact]
    public async Task Amend_OfADishTheKitchenStarted_NeedsAReason_AndHasNoRestockChoice()
    {
        var handler = OrderWith(Detail(OrderStatus.Preparing, true, KitchenOrderStatus.Preparing), caps: null);
        var page = await OpenAmendSheetAsync(handler);

        page.FindAll("[data-testid=amend-disposition]").Should().BeEmpty("started food is never put back on stock");
        await page.Find("[data-testid=confirm-amend]").ClickAsync(new MouseEventArgs());

        handler.Calls.Should().NotContain(c => c.Contains("/amend", StringComparison.Ordinal), "the reason is required once the kitchen has started");
        page.FindAll("[data-testid=confirm-amend]").Should().ContainSingle("the sheet stays open");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Amend_OfAStartedDish_WhenTheServerWantsAManager_OpensTheApprovalSheet_AndRepeatsWithTheToken()
    {
        var order = Named(Detail(OrderStatus.Preparing, true, KitchenOrderStatus.Preparing));
        var handler = OrderWith(order, caps: null);
        var original = handler.Respond;
        handler.Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/api/orders/1/items/11/amend") => order,
            ("POST", "/api/auth/approval") => new ApprovalTokenResponse { Token = "TOKEN-9", ApproverId = 3, ApproverUsername = "mgr", ActionType = "void", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2) },
            _ => original(r),
        };
        handler.Raw = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/orders/1/items/11/amend"
            && handler.Bodies.Count > 0 && !handler.Bodies[^1].Contains("TOKEN-9", StringComparison.Ordinal)
                ? Refusal(ErrorCodes.ApprovalRequired)
                : null;
        var page = await OpenAmendSheetAsync(handler);

        page.Find("[data-testid=amend-reason]").Change("Guest left");
        await page.Find("[data-testid=confirm-amend]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => page.Find("[data-testid=approval-message]").TextContent.Should().Contain("taking Chicken Biryani off the order"));
        page.Find("[data-testid=approval-user]").Input("mgr");
        page.Find("[data-testid=approval-password]").Input("pw-123");
        await page.Find("[data-testid=approval-submit]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => handler.Calls.Count(c => c == "POST /api/orders/1/items/11/amend").Should().Be(2));
        handler.Calls.Should().Contain("POST /api/auth/approval");
        var second = handler.Bodies.Last(b => b.Contains("TOKEN-9", StringComparison.Ordinal));
        JsonProp(second, "reason").Should().Be("Guest left");
        handler.Bodies.Where(b => b.Contains("pw-123", StringComparison.Ordinal)).Should().HaveCount(1, "the password travels only in the approval request");
        page.WaitForAssertion(() => page.FindAll("[data-testid=approval-message]").Should().BeEmpty());
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Amend_AWrongManagerPassword_ShowsTheMessage_AndKeepsTheSheet()
    {
        var order = Named(Detail(OrderStatus.Preparing, true, KitchenOrderStatus.Preparing));
        var handler = OrderWith(order, caps: null);
        handler.Raw = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/orders/1/items/11/amend" ? Refusal(ErrorCodes.ApprovalRequired)
            : r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/auth/approval" ? Refusal(ErrorCodes.Unauthenticated) : null;
        var page = await OpenAmendSheetAsync(handler);
        page.Find("[data-testid=amend-reason]").Change("Guest left");
        await page.Find("[data-testid=confirm-amend]").ClickAsync(new MouseEventArgs());
        page.WaitForAssertion(() => page.FindAll("[data-testid=approval-user]").Should().HaveCount(1));

        page.Find("[data-testid=approval-user]").Input("mgr");
        page.Find("[data-testid=approval-password]").Input("wrong");
        await page.Find("[data-testid=approval-submit]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => page.Find("[data-testid=approval-error]").TextContent.Should().Contain("not accepted"));
        handler.Calls.Count(c => c == "POST /api/orders/1/items/11/amend").Should().Be(1, "no token, so the amend was not repeated");
        await StopRealtimeAsync();
    }

    // ---- Restock / Waste for food the kitchen has not started (Phase 11, STK-001/002) ----------------------------------------------

    [Theory]
    [InlineData("Put back on stock", "Restock")]
    [InlineData("Write off", "Waste")]
    [InlineData("Automatic", null)]
    public async Task Amend_OfUnstartedFood_SendsTheSupervisorsChoice(string label, string? expected)
    {
        var order = Detail(OrderStatus.Submitted, true, KitchenOrderStatus.New);
        var handler = OrderWith(order, caps: null);
        var original = handler.Respond;
        handler.Respond = r => r.RequestUri!.AbsolutePath == "/api/orders/1/items/11/amend" ? order : original(r);
        var page = await OpenAmendSheetAsync(handler);

        page.Find("[data-testid=amend-disposition]").QuerySelectorAll("button").Select(b => b.TextContent.Trim()).Should().Equal("Automatic", "Put back on stock", "Write off");
        await page.InvokeAsync(() => page.Find("[data-testid=amend-disposition]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == label).Click());
        await page.Find("[data-testid=confirm-amend]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/items/11/amend"));
        var body = handler.Bodies[handler.Calls.IndexOf("POST /api/orders/1/items/11/amend")];
        JsonProp(body, "disposition").Should().Be(expected, "no choice means the server decides by the kitchen's progress");
        JsonProp(body, "kind").Should().Be("Cancel");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task CancelLine_OfUnstartedFood_OffersTheChoice_AndSendsIt()
    {
        var order = Detail(OrderStatus.Submitted, true, KitchenOrderStatus.New);
        var handler = OrderWith(order, caps: null);
        var original = handler.Respond;
        handler.Respond = r => r.RequestUri!.AbsolutePath == "/api/orders/1/items/11/cancel" ? order : original(r);
        var page = await RenderDetailsAsync(handler);
        await page.InvokeAsync(() => page.FindAll(".tabs .tab").Single(t => t.TextContent.Contains("Items")).Click());

        await page.InvokeAsync(() => page.Find("[data-testid=cancel-line]").Click());
        await page.InvokeAsync(() => page.Find("[data-testid=cancel-line-disposition]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Write off").Click());
        await page.Find("[data-testid=confirm-cancel-line]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/items/11/cancel"));
        JsonProp(handler.Bodies[handler.Calls.IndexOf("POST /api/orders/1/items/11/cancel")], "disposition").Should().Be("Waste");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task CancelLine_OfAStartedDish_HasNoChoice()
    {
        var page = await RenderDetailsAsync(OrderWith(Detail(OrderStatus.Preparing, true, KitchenOrderStatus.Preparing), caps: null));
        await page.InvokeAsync(() => page.FindAll(".tabs .tab").Single(t => t.TextContent.Contains("Items")).Click());

        await page.InvokeAsync(() => page.Find("[data-testid=cancel-line]").Click());

        page.FindAll("[data-testid=cancel-line-disposition]").Should().BeEmpty();
        page.FindAll("[data-testid=confirm-cancel-line]").Should().ContainSingle();
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task CancelOrder_SendsTheRestockChoice()
    {
        var order = Detail(OrderStatus.Submitted, true, KitchenOrderStatus.New);
        var handler = OrderWith(order, caps: null);
        var original = handler.Respond;
        handler.Respond = r => r.RequestUri!.AbsolutePath == "/api/orders/1/cancel" ? order : original(r);
        var page = await RenderDetailsAsync(handler);

        await page.InvokeAsync(() => page.Find("[data-action=cancel]").Click());
        page.Find("[data-testid=cancel-reason]").Change("Guest left before ordering");
        await page.InvokeAsync(() => page.Find("[data-testid=cancel-disposition]").QuerySelectorAll("button").Single(b => b.TextContent.Trim() == "Put back on stock").Click());
        await page.Find("[data-testid=confirm-cancel]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/cancel"));
        var body = handler.Bodies[handler.Calls.IndexOf("POST /api/orders/1/cancel")];
        JsonProp(body, "disposition").Should().Be("Restock");
        JsonProp(body, "reason").Should().Be("Guest left before ordering");
        await StopRealtimeAsync();
    }

    // ---- change seats (release reason Moved) ----------------------------------------------------------------------------------------

    private RouteHandler SeatedParty(out OrderDetailDto order)
    {
        order = Detail(OrderStatus.Preparing, canModify: true) with
        {
            Chairs = new[]
            {
                new OrderChairDto { Id = 1, OrderId = 1, ChairId = 51, ChairNumber = 1, TableId = 5, TableCode = "T05", IsActive = true },
                new OrderChairDto { Id = 2, OrderId = 1, ChairId = 52, ChairNumber = 2, TableId = 5, TableCode = "T05", IsActive = true },
            },
        };
        // One group only (FLR-001: a table with two groups opens no order by default).
        var table = new TableDetailDto { Table = GroupsTable(Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Free), Chair(4, ChairStatus.Free)) with { BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, OrderNumber = 1005, ChairNumbers = new[] { 1, 2 } } } } };
        var placed = order;
        return new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => table,
                ("GET", "/api/orders/1") => placed,
                ("POST", "/api/orders/1/chairs/change") => placed,
                _ => null,
            },
        };
    }

    [Fact]
    public async Task ChangeSeats_MovesThePartyToFreeChairs_WithReasonMoved()
    {
        var handler = SeatedParty(out _);
        var page = await RenderDetailsAsync(handler);

        await page.InvokeAsync(() => page.Find("[data-action=change-seats]").Click());
        page.Find("[data-testid=confirm-move-seats]").HasAttribute("disabled").Should().BeTrue("nothing chosen yet");
        page.FindAll("[data-testid=move-leave-chair]").Select(b => b.TextContent.Trim()).Should().Equal("T05-C1", "T05-C2");
        page.FindAll("[data-testid=move-take-chair]").Select(b => b.TextContent.Trim()).Should().Equal("T05-C3", "T05-C4");

        await page.InvokeAsync(() => page.FindAll("[data-testid=move-leave-chair]")[0].Click());
        await page.InvokeAsync(() => page.FindAll("[data-testid=move-take-chair]")[0].Click());
        page.FindAll("[data-testid=move-leave-chair]")[0].GetAttribute("aria-pressed").Should().Be("true");
        await page.Find("[data-testid=confirm-move-seats]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/chairs/change"));
        var body = JsonSerializer.Deserialize<ChangeOrderChairsRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/orders/1/chairs/change")], PosJson.Options)!;
        body.RemoveChairIds.Should().Equal(51);
        body.AddChairIds.Should().Equal(53);
        body.Reason.Should().Be(ChairReleaseReason.Moved);
        body.RowVersion.Should().Be("RV1");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ChangeSeats_ALoneChairCannotBeGivenUpWithoutTakingAnother()
    {
        var handler = SeatedParty(out _);
        var page = await RenderDetailsAsync(handler);
        await page.InvokeAsync(() => page.Find("[data-action=change-seats]").Click());

        await page.InvokeAsync(() => page.FindAll("[data-testid=move-leave-chair]")[0].Click());
        await page.InvokeAsync(() => page.FindAll("[data-testid=move-leave-chair]")[1].Click());

        page.Find("[data-testid=confirm-move-seats]").HasAttribute("disabled").Should().BeTrue("a party keeps at least one chair");
        await page.InvokeAsync(() => page.FindAll("[data-testid=move-take-chair]")[1].Click());
        page.Find("[data-testid=confirm-move-seats]").HasAttribute("disabled").Should().BeFalse("taking a free chair makes the move whole");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task ChangeSeats_IsNotOffered_ToAUserWhoCannotTakeOrders()
    {
        var handler = SeatedParty(out _);
        AddPageServices(await SignInAsync(new[] { Roles.Cashier }, Permissions.TablesView), handler);
        var page = RenderComponent<TableDetailsPage>(p => p.Add(x => x.Id, 5));
        page.WaitForAssertion(() => page.FindAll(".detail-card").Should().ContainSingle());
        await Task.Delay(300);

        page.FindAll("[data-action=change-seats]").Should().BeEmpty();
        await StopRealtimeAsync();
    }
}
