using System.Text.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace HotelPOS.Client.Tests;

// Client UAT 2026-12-09 (merged tables) (Android): "Add guests to Bill A" seats more guests on the bill that exists - one change-chairs request for that
// order with the new guest count, never a new order - separate from tagging a dish for a chair and from Continue order.
public sealed partial class WaiterScreensTests
{
    private RouteHandler BillAOnC1C2(out OrderDetailDto order, OrderStatus status = OrderStatus.Preparing)
    {
        order = Detail(status, canModify: true) with
        {
            BillLetter = "A",
            Chairs = new[]
            {
                new OrderChairDto { Id = 1, OrderId = 1, ChairId = 51, ChairNumber = 1, TableId = 5, TableCode = "T05", IsActive = true },
                new OrderChairDto { Id = 2, OrderId = 1, ChairId = 52, ChairNumber = 2, TableId = 5, TableCode = "T05", IsActive = true },
            },
        };
        var table = new TableDetailDto
        {
            Table = GroupsTable(Chair(1, ChairStatus.Occupied, "A", 1), Chair(2, ChairStatus.Occupied, "A", 1), Chair(3, ChairStatus.Free), Chair(4, ChairStatus.Reserved)) with
            {
                BillLetters = new[] { new BillLetterDto { Letter = "A", State = BillLetterState.Mine, OrderId = 1, OrderNumber = 1005, ChairNumbers = new[] { 1, 2 } } },
            },
        };
        var placed = order;
        return new RouteHandler
        {
            Respond = r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
            {
                ("GET", "/api/tables/5") => table,
                ("GET", "/api/orders/1") => placed,
                ("POST", "/api/orders/1/chairs/change") => placed with { GuestCount = 3 },
                _ => null,
            },
        };
    }

    [Fact]
    public async Task AddGuestsToBillA_TakesTheFreeChairForThatOrder_WithTheNewGuestCount()
    {
        var handler = BillAOnC1C2(out _);
        var page = await RenderDetailsAsync(handler);

        page.Find("[data-testid=party-summary]").TextContent.Should().Contain("Bill A").And.Contain("#1005").And.Contain("2 of 4 chairs allocated");
        await page.InvokeAsync(() => page.Find("[data-action=add-guests]").Click());
        page.Find("[data-testid=confirm-add-guests]").HasAttribute("disabled").Should().BeTrue("nothing chosen yet");
        var chairs = page.FindAll("[data-testid=add-guests-chair]");
        chairs.Select(c => c.GetAttribute("data-chair-state")).Should().Equal("mine", "mine", "Free", "Reserved");
        chairs[0].HasAttribute("disabled").Should().BeTrue("the bill's own chairs stay as they are");
        chairs[3].HasAttribute("disabled").Should().BeTrue("a reserved chair is never offered");

        await page.InvokeAsync(() => page.FindAll("[data-testid=add-guests-chair]")[2].Click());
        page.Find("[data-testid=add-guests-summary]").TextContent.Should().Contain("2 guests + 1 = 3 guests on one bill");
        await page.Find("[data-testid=confirm-add-guests]").ClickAsync(new MouseEventArgs());

        page.WaitForAssertion(() => handler.Calls.Should().Contain("POST /api/orders/1/chairs/change"));
        var body = JsonSerializer.Deserialize<ChangeOrderChairsRequest>(handler.Bodies[handler.Calls.IndexOf("POST /api/orders/1/chairs/change")], PosJson.Options)!;
        body.AddChairIds.Should().Equal(53);
        body.RemoveChairIds.Should().BeEmpty();
        body.GuestCount.Should().Be(3);
        body.RowVersion.Should().Be("RV1");
        handler.Calls.Should().NotContain(c => c.StartsWith("POST /api/orders", StringComparison.Ordinal) && c != "POST /api/orders/1/chairs/change", "no new order or bill");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task AddGuests_IsNotOffered_OnceTheBillIsRequested()
    {
        var handler = BillAOnC1C2(out _, OrderStatus.BillRequested);
        var page = await RenderDetailsAsync(handler);

        page.FindAll("[data-action=add-guests]").Should().BeEmpty();
        await StopRealtimeAsync();
    }
}
