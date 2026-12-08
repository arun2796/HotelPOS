using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Phase 20.6: the waiter's home shows only their own tables, ready orders and bill requests, with counts.</summary>
public class WaiterHomePageTests : TestContext
{
    private const int Me = 7;

    public WaiterHomePageTests()
    {
        DefaultWaitTimeout = TimeSpan.FromSeconds(15);
    }

    private sealed class StubTransport : ISessionTransport
    {
        public Task<ApiResult<LoginResponse>> SignInAsync(LoginRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<LoginResponse>.Ok(new LoginResponse
            {
                AccessToken = "token",
                AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
                User = new CurrentUserDto { Id = Me, Username = "waiter1", DisplayName = "Asha", Roles = new[] { Roles.Waiter }, Permissions = new[] { Permissions.TablesView } },
            }, HttpStatusCode.OK));

        public Task<ApiResult<LoginResponse>> RefreshAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<LoginResponse>.Fail(ErrorCodes.Unauthenticated, "none", HttpStatusCode.Unauthorized));

        public Task SignOutAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class OrdersHandler : HttpMessageHandler
    {
        public List<OrderSummaryDto> Orders { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(ApiResponse.Ok(Orders), options: PosJson.Options) });
    }

    private static OrderSummaryDto Order(int id, string table, int waiter, OrderStatus status) => new()
    {
        Id = id, OrderNumber = 100 + id, TableId = id, TableCode = table, WaiterId = waiter, WaiterName = "w", GuestCount = 2, ItemCount = 3,
        Status = status, ApproxTotal = 450m, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-id),
    };

    private async Task<IRenderedComponent<HomePage>> RenderHomeAsync(HttpMessageHandler handler)
    {
        var host = new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") };
        var auth = new WebAuthState(new StubTransport(), host);
        await auth.SignInAsync("waiter1", "x", "WEB-1", DeviceType.Waiter);
        Services.AddSingleton<IClientHost>(host);
        Services.AddSingleton(auth);
        Services.AddSingleton<IBrowserStorage>(new FakeBrowserStorage());
        Services.AddSingleton<NotificationCenter>();
        Services.AddSingleton(new WebApiClient(new HttpClient(handler), host, auth));
        Services.AddSingleton<WaiterApi>();
        Services.AddSingleton<WebRealtimeClient>();
        Services.AddSingleton<ShellState>();
        Services.AddSingleton<ToastService>(); // Phase 15: the Home page confirms pickups with a toast
        Services.AddSingleton<DraftStore>(); // the waiter-home section lists on-device drafts
        Services.AddSingleton<IdempotentSender>();
        return RenderComponent<HomePage>();
    }

    private static string Kpi(IRenderedComponent<HomePage> page, string id) => page.Find($"#{id} .kpi-value").TextContent;

    [Fact]
    public async Task Home_CountsOnlyMyTables_Ready_AndBillRequests()
    {
        var handler = new OrdersHandler();
        handler.Orders.Add(Order(1, "T01", Me, OrderStatus.Preparing));
        handler.Orders.Add(Order(2, "T02", Me, OrderStatus.Ready));
        handler.Orders.Add(Order(3, "T03", Me, OrderStatus.BillRequested));
        handler.Orders.Add(Order(4, "T04", 99, OrderStatus.Ready));

        var page = await RenderHomeAsync(handler);
        page.WaitForAssertion(() => Kpi(page, "home-my-tables").Should().Be("3"));

        // Phase 21 W3: KPI tiles instead of three headed lists; only counts the active-orders call can answer.
        Kpi(page, "home-open-orders").Should().Be("3");
        Kpi(page, "home-ready").Should().Be("1");
        Kpi(page, "home-bills").Should().Be("1");
        page.Find("#home-my-tables .kpi-label").TextContent.Should().Be("My tables");
        page.Markup.Should().Contain("T02").And.NotContain("T04", "another waiter's table is not mine");
        page.FindAll("[data-testid=attention] button.order-card").Should().HaveCount(2, "one ready order and one bill request need a hand");
        page.FindAll("[data-testid=attention] [data-testid=order-status]").Select(s => s.TextContent).Should().Equal("Ready", "Bill requested");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Home_WithNothingOpen_ShowsEmptyHints()
    {
        var page = await RenderHomeAsync(new OrdersHandler());
        page.WaitForAssertion(() => page.Markup.Should().Contain("No tables with an open order"));

        Kpi(page, "home-ready").Should().Be("0");
        page.FindAll("[data-testid=attention]").Should().BeEmpty();
        page.Markup.Should().Contain("No activity yet on this device");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    // Busy-service ordering (2026-12-07 walkthrough, 28-table floor): food to carry and bills to collect come before My tables,
    // the whole floor is not drawn as cards on Home (Tables tab has it), and Home no longer downloads the full table map.
    private sealed class HomeRoutesHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = new();
        public WaiterHomeDto Home { get; init; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Paths) { Paths.Add(path); }
            object body = path.EndsWith("/api/waiter/home", StringComparison.Ordinal) ? Home : new List<OrderSummaryDto>();
            var content = body is WaiterHomeDto h ? JsonContent.Create(ApiResponse.Ok(h), options: PosJson.Options) : JsonContent.Create(ApiResponse.Ok((List<OrderSummaryDto>)body), options: PosJson.Options);
            return Task.FromResult(new HttpResponseMessage(path.EndsWith("/api/tables/my", StringComparison.Ordinal) ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = content });
        }
    }

    [Fact]
    public async Task Home_PutsReadyFoodAndBillsFirst_ListsFreeTablesCompactly_AndSkipsTheTableMap()
    {
        var handler = new HomeRoutesHandler
        {
            Home = new WaiterHomeDto
            {
                ReadyTickets = new[] { new WaiterTicketDto { Id = 5, TicketNumber = "K-5", OrderId = 1, TableCode = "T03", Status = KitchenOrderStatus.Ready, ItemSummary = "2 x Dosa" } },
                BillRequests = new[] { Order(2, "T04", Me, OrderStatus.Billed) },
                AvailableTables = Enumerable.Range(1, 25).Select(i => new WaiterAvailableTableDto { Id = i, Code = $"T{i:00}", Capacity = 4 }).ToArray(),
                AvailableTableCount = 25,
            },
        };

        var page = await RenderHomeAsync(handler);

        page.WaitForAssertion(() => page.FindAll("[data-testid=ready-ticket]").Should().HaveCount(1));
        var markup = page.Markup;
        markup.IndexOf("data-testid=\"ready-tickets\"", StringComparison.Ordinal).Should().BeLessThan(markup.IndexOf("My tables ·", StringComparison.Ordinal), "ready food is the first thing a waiter acts on");
        markup.IndexOf("data-testid=\"bill-requests\"", StringComparison.Ordinal).Should().BeLessThan(markup.IndexOf("My tables ·", StringComparison.Ordinal));
        page.FindAll("[data-testid=home-floor-map]").Should().BeEmpty("the floor is not drawn twice on Home");
        page.FindAll("[data-testid=available-table]").Should().HaveCount(25);
        page.FindAll("[data-testid=home-all-clear]").Should().BeEmpty();
        lock (handler.Paths) { handler.Paths.Should().NotContain(p => p.EndsWith("/api/tables", StringComparison.Ordinal), "Home needs only the summary, not every table and chair"); }
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task Home_WithNothingPending_ShowsOneAllClearLineInsteadOfFiveEmptySections()
    {
        var page = await RenderHomeAsync(new HomeRoutesHandler());

        page.WaitForAssertion(() => page.FindAll("[data-testid=home-all-clear]").Should().HaveCount(1));
        page.Markup.Should().NotContain("No open groups").And.NotContain("Nothing ready yet").And.NotContain("No held orders");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }
}
