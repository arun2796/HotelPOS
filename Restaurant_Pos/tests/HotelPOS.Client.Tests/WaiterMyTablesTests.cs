using System.Net;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace HotelPOS.Client.Tests;

public sealed class WaiterMyTablesTests : TestContext
{
    private const int Me = 7;

    public WaiterMyTablesTests()
    {
        DefaultWaitTimeout = TimeSpan.FromSeconds(15);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private async Task<WebAuthState> SignInAsync()
    {
        var host = new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") };
        var transport = Substitute.For<ISessionTransport>();
        transport.SignInAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(new LoginResponse
        {
            AccessToken = "token",
            AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            User = new CurrentUserDto
            {
                Id = Me,
                Username = "waiter1",
                DisplayName = "Asha",
                Roles = new[] { Roles.Waiter },
                Permissions = new[] { Permissions.TablesView, Permissions.TablesOperate, Permissions.OrdersCreate },
            },
        }, HttpStatusCode.OK));
        var auth = new WebAuthState(transport, host);
        (await auth.SignInAsync("waiter1", "x", "WEB-1", DeviceType.Waiter)).Success.Should().BeTrue();
        return auth;
    }

    [Fact]
    public async Task HomeAndTables_RenderMyTablesFromServer_SeparateFromAllTables()
    {
        var host = new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") };
        var auth = await SignInAsync();
        var storage = new FakeBrowserStorage();
        var handler = new WaiterScreensTests.RouteHandler
        {
            Respond = req => req.RequestUri!.AbsolutePath switch
            {
                "/api/orders/active" => new List<OrderSummaryDto>
                {
                    new() { Id = 1, OrderNumber = 101, TableId = 1, TableCode = "T01", WaiterId = Me, WaiterName = "Asha", GuestCount = 3, ItemCount = 2, Status = OrderStatus.Ready, ApproxTotal = 450m, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-5) },
                    new() { Id = 2, OrderNumber = 102, TableId = 2, TableCode = "T02", WaiterId = 99, WaiterName = "Ravi", GuestCount = 2, ItemCount = 1, Status = OrderStatus.Preparing, ApproxTotal = 200m, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-3) },
                },
                "/api/tables/my" => new WaiterTablesOverviewDto
                {
                    TableCount = 1,
                    TotalGuestCount = 3,
                    ActiveOrderCount = 1,
                    ReadyItemCount = 2,
                    BillRequestedCount = 0,
                    TotalOrderAmount = 450m,
                    ServerTimeUtc = DateTime.UtcNow,
                    Tables = new[]
                    {
                        new MyTableDto
                        {
                            TableId = 1, TableCode = "T01", SectionName = "Main", GuestCount = 3,
                            ActiveOrderCount = 1, PrimaryOrderId = 1, PrimaryOrderNumber = 101,
                            PrimaryOrderStatus = OrderStatus.Ready, ReadyItemCount = 2,
                            BillRequestStatus = "None", HasBillRequested = false,
                            LastActivityUtc = DateTime.UtcNow.AddMinutes(-2), OrderAmount = 450m,
                        },
                    },
                },
                "/api/tables" => new TableMapDto
                {
                    ServerTimeUtc = DateTime.UtcNow,
                    Sections = new[]
                    {
                        new TableMapSectionDto
                        {
                            Id = 1, Name = "Main", IsActive = true, SortOrder = 1,
                            Tables = new[]
                            {
                                new TableDto { Id = 1, Code = "T01", Capacity = 4, IsActive = true, Status = TableStatus.Ready, GuestCount = 3 },
                                new TableDto { Id = 2, Code = "T02", Capacity = 4, IsActive = true, Status = TableStatus.Preparing, GuestCount = 2 },
                            },
                        },
                    },
                },
                "/api/sections/1/layout" => new FloorLayoutDto { SectionId = 1, SectionName = "Main", Tables = Array.Empty<FloorTableDto>() },
                _ => null,
            },
        };

        Services.AddSingleton<IClientHost>(host);
        Services.AddSingleton(auth);
        Services.AddSingleton<IBrowserStorage>(storage);
        Services.AddSingleton(new WebApiClient(new HttpClient(handler), host, auth));
        Services.AddSingleton<WaiterApi>();
        Services.AddSingleton<FloorLayoutApi>();
        Services.AddSingleton<WebRealtimeClient>();
        Services.AddSingleton<DraftStore>();
        Services.AddSingleton<DeviceIdentity>();
        Services.AddSingleton<NotificationCenter>();
        Services.AddSingleton<ShellState>();
        Services.AddSingleton<ToastService>();

        var home = RenderComponent<HomePage>();
        home.WaitForAssertion(() => home.FindAll("[data-testid=my-table-card]").Should().HaveCount(1));
        home.Find("[data-testid=my-tables]").TextContent.Should().Contain("T01").And.Contain("2 ready items").And.NotContain("T02");

        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        nav.NavigateTo("/tables?view=mine");
        var tablesPage = RenderComponent<TablesPage>();
        tablesPage.WaitForAssertion(() => tablesPage.FindAll("[data-testid=my-table-card]").Should().HaveCount(1));
        tablesPage.Find("[data-testid=my-tables-list]").TextContent.Should().Contain("T01").And.NotContain("T02");
        tablesPage.Find("[data-testid=my-tables-summary]").TextContent.Should().Contain("1 table").And.Contain("3 guests");

        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }
}
