using Bunit;
using HotelPOS.Client.Pages;
using HotelPOS.Client.Pages.Waiter;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Orders;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace HotelPOS.Client.Tests;

// Phase 6 layout export: each fact renders one real waiter page with data and (only when HOTELPOS_MARKUP_EXPORT is set)
// saves its markup for tools/layout-audit. They are ordinary passing tests otherwise.
public sealed partial class WaiterScreensTests
{
    [Fact]
    public async Task LayoutExport_Tables()
    {
        AddPageServices(await WaiterAsync(), new RouteHandler { Respond = r => r.RequestUri!.AbsolutePath == "/api/tables" ? Map() : null });
        var page = RenderComponent<TablesPage>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=table-card]").Count.Should().BeGreaterThan(0));
        await Task.Delay(300);
        LayoutExport.Save("waiter-tables", page.Markup);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_Home()
    {
        var handler = new RouteHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/api/orders/active" => new List<OrderSummaryDto> { Summary(3, "T03", Me, OrderStatus.Preparing, 90), Summary(5, "T05", Me, OrderStatus.Ready, 115) },
                "/api/tables" => Map(),
                _ => null,
            },
        };
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderComponent<HomePage>();
        page.WaitForAssertion(() => page.Find("[data-testid=quick-new-order]").Should().NotBeNull());
        await Task.Delay(300);
        LayoutExport.Save("waiter-home", page.Markup);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_OrderBuilder()
    {
        var page = await RenderBuilderAsync(MenuHandler());
        LayoutExport.Save("waiter-order-builder", page.Markup);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_TableDetails()
    {
        var handler = new RouteHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/api/tables/5" => Table5(TableStatus.Occupied, 1),
                "/api/orders/1" => Detail(OrderStatus.Ready, true, KitchenOrderStatus.Ready, false),
                _ => null,
            },
        };
        var page = await RenderDetailsAsync(handler);
        LayoutExport.Save("waiter-table-details", page.Markup);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_MyOrders()
    {
        var handler = new RouteHandler
        {
            Respond = r => r.RequestUri!.AbsolutePath switch
            {
                "/api/orders/active" => new List<OrderSummaryDto>
                {
                    Summary(3, "T03", Me, OrderStatus.Preparing, 90),
                    Summary(5, "T05", Me, OrderStatus.Ready, 115),
                    Summary(7, "T07", Me, OrderStatus.BillRequested, 40),
                },
                "/api/orders" => new PagedResult<OrderSummaryDto> { Items = Array.Empty<OrderSummaryDto>(), Page = 1, PageSize = 200, TotalCount = 0 },
                _ => null,
            },
        };
        AddPageServices(await WaiterAsync(), handler);
        var page = RenderComponent<MyOrdersPage>();
        page.WaitForAssertion(() => page.FindAll("[data-testid=order-card]").Count.Should().BeGreaterThan(0));
        await Task.Delay(300);
        LayoutExport.Save("waiter-my-orders", page.Markup);
        await StopRealtimeAsync();
    }

    [Fact]
    public async Task LayoutExport_SignIn()
    {
        var handler = new RouteHandler { Respond = r => r.RequestUri!.AbsolutePath == "/api/system/info" ? new SystemInfoDto { RestaurantName = "Saravana Bhavan" } : null };
        var auth = new WebAuthState(Substitute.For<ISessionTransport>(), _host);
        Services.AddSingleton<IClientHost>(_host);
        Services.AddSingleton(auth);
        Services.AddSingleton<IBrowserStorage>(_storage);
        Services.AddSingleton<DeviceIdentity>();
        Services.AddSingleton(new WebApiClient(new HttpClient(handler), _host, auth));
        Services.AddSingleton<WebRealtimeClient>();
        var page = RenderComponent<SignIn>();
        page.WaitForAssertion(() => page.Find(".signin-brand").TextContent.Should().Be("Saravana Bhavan"));
        LayoutExport.Save("signin", page.Markup);
    }
}
