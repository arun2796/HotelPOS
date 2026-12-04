using Bunit;
using FluentAssertions;
using HotelPOS.Client.Services;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

// FPG wave 2 (BD-32): the table page offers "Seat next waiting party" (POST api/reservations/waitlist/promote/{tableId}) to staff who hold
// reservations.manage, while the table has a free chair; a clear message shows when no waiting party fits.
public sealed partial class WaiterScreensTests
{
    private static TableDetailDto TableWithChairs(params ChairStatus[] chairs) => new()
    {
        Table = new TableDto
        {
            Id = 5, Code = "T05", SectionName = "Ground Floor", Capacity = chairs.Length, Status = TableStatus.Available, RowVersion = "TRV",
            Chairs = chairs.Select((s, i) => new ChairDto { Id = 50 + i, TableId = 5, TableCode = "T05", Number = i + 1, Status = s }).ToArray(),
        },
    };

    private async Task<(IRenderedComponent<HotelPOS.Client.Pages.Waiter.TableDetailsPage> Page, RouteHandler Handler)> WaitlistPageAsync(
        TableDetailDto detail, string[] permissions, Func<HttpRequestMessage, HttpResponseMessage?>? raw = null)
    {
        var handler = new RouteHandler
        {
            Raw = raw,
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/api/tables/5" => detail,
                "/api/reservations/waitlist/promote/5" => new WaitlistEntryDto { Id = 3, CustomerName = "Meena", GuestCount = 3, AssignedTableId = 5 },
                _ => null,
            },
        };
        AddPageServices(await SignInAsync(new[] { Roles.Waiter }, permissions), handler);
        var page = RenderComponent<HotelPOS.Client.Pages.Waiter.TableDetailsPage>(p => p.Add(x => x.Id, 5));
        page.WaitForAssertion(() => page.FindAll(".detail-card").Should().ContainSingle());
        await Task.Delay(300);
        return (page, handler);
    }

    private static readonly string[] WithManage = { Permissions.TablesView, Permissions.OrdersCreate, Permissions.TablesOperate, Permissions.ReservationsManage };
    private static readonly string[] WithoutManage = { Permissions.TablesView, Permissions.OrdersCreate, Permissions.TablesOperate };

    [Fact]
    public async Task Waitlist_ButtonCallsThePromoteRoute_AndConfirmsWhoWasSeated()
    {
        var (page, handler) = await WaitlistPageAsync(TableWithChairs(ChairStatus.Free, ChairStatus.Free, ChairStatus.Occupied), WithManage);

        await page.Find("[data-action=promote-waitlist]").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        handler.Calls.Should().Contain("POST /api/reservations/waitlist/promote/5");
        Services.GetRequiredService<ToastService>().Items.Should().Contain(t => t.Text.Contains("Meena") && t.Text.Contains("T05"));
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Waitlist_WhenNoPartyFits_ShowsTheServerReason()
    {
        var (page, _) = await WaitlistPageAsync(TableWithChairs(ChairStatus.Free, ChairStatus.Occupied), WithManage,
            r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/api/reservations/waitlist/promote/5"
                ? new HttpResponseMessage((System.Net.HttpStatusCode)422)
                {
                    Content = new StringContent(
                        "{\"success\":false,\"message\":\"No waiting party fits the 1 free chair of table T05.\",\"errors\":[{\"code\":\"BUSINESS_RULE\",\"message\":\"No waiting party fits the 1 free chair of table T05.\"}]}",
                        System.Text.Encoding.UTF8, "application/json"),
                }
                : null);

        await page.Find("[data-action=promote-waitlist]").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        Services.GetRequiredService<ToastService>().Items.Should().Contain(t => t.Text == "No waiting party fits the 1 free chair of table T05.");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Waitlist_ButtonIsHidden_WithoutReservationsManage_OrWithNoFreeChair()
    {
        var (noPermission, _) = await WaitlistPageAsync(TableWithChairs(ChairStatus.Free, ChairStatus.Free), WithoutManage);
        noPermission.FindAll("[data-action=promote-waitlist]").Should().BeEmpty("the server route needs reservations.manage");
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task Waitlist_ButtonIsHidden_WhenEveryChairIsTaken()
    {
        var (full, _) = await WaitlistPageAsync(TableWithChairs(ChairStatus.Occupied, ChairStatus.PaidSeated), WithManage);
        full.FindAll("[data-action=promote-waitlist]").Should().BeEmpty("no free chair, nothing to seat");
        await StopRealtimeAsync();
    }
}
