using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Layout;
using HotelPOS.Client.Services;
using HotelPOS.Client.Shared;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Android audit (item 4): the navigation shell for each role the Android app supports. The waiter bar (phone bottom bar, tablet
/// rail: the same nav element) and the kitchen header carry the right items, and exactly the tab of the screen shown is marked current,
/// including an order opened from My orders and the table-less new-order builder.
/// </summary>
public sealed class ShellNavigationPerRoleTests : TestContext
{
    public ShellNavigationPerRoleTests()
    {
        DefaultWaitTimeout = TimeSpan.FromSeconds(15);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private sealed class EmptyApi : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(ApiResponse.Ok(new List<string>()), options: PosJson.Options) });
    }

    private async Task SignInAsync(string role, params string[] permissions)
    {
        var transport = Substitute.For<ISessionTransport>();
        transport.SignInAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(new LoginResponse
        {
            AccessToken = "a",
            AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            User = new CurrentUserDto { Id = 7, Username = "u", DisplayName = "Asha Rao", Roles = new[] { role }, Permissions = permissions },
        }, HttpStatusCode.OK));
        var host = new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") };
        var auth = new WebAuthState(transport, host);
        (await auth.SignInAsync("u", "x", "AND-1", DeviceType.Waiter)).Success.Should().BeTrue();
        Services.AddSingleton<IClientHost>(host);
        Services.AddSingleton(auth);
        Services.AddSingleton(new WebApiClient(new HttpClient(new EmptyApi()), host, auth));
        Services.AddSingleton<WaiterApi>();
        Services.AddSingleton<DeviceIdentity>();
        Services.AddSingleton<IBrowserStorage>(new FakeBrowserStorage());
        Services.AddSingleton(Substitute.For<IAlertSignal>());
        Services.AddSingleton<WebRealtimeClient>();
        Services.AddSingleton<ShellState>();
        Services.AddSingleton<ToastService>();
        Services.AddSingleton<NotificationCenter>();
        Services.AddSingleton<NotificationPreferences>();
        Services.AddSingleton<NotificationRouter>();
    }

    private IRenderedComponent<MainLayout> Layout(string route)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(route);
        return RenderComponent<MainLayout>(p => p.Add(c => c.Body, (RenderFragment)(b => b.AddContent(0, "page-body"))));
    }

    private static string[] CurrentItems(IRenderedComponent<MainLayout> layout, string nav) =>
        layout.FindAll($"{nav} > *").Where(e => e.GetAttribute("aria-current") == "page" || e.ClassList.Contains("active"))
            .Select(e => e.TextContent.Trim()).ToArray();

    [Theory]
    [InlineData("home", "Home")]
    [InlineData("tables", "Tables")]
    [InlineData("tables/5", "Tables")]
    [InlineData("tables/5/order", "Tables")]
    [InlineData("my-orders", "Orders")]
    [InlineData("orders/12", "Orders")]
    [InlineData("orders/12/add", "Orders")]
    [InlineData("orders/new", "New order")]
    public async Task Waiter_BottomBarOrRail_MarksOnlyTheTabOfTheScreenShown(string route, string current)
    {
        await SignInAsync(Roles.Waiter, Permissions.TablesView, Permissions.OrdersCreate);
        var layout = Layout(route);

        layout.Find(".shell").ClassList.Should().Contain("waiter");
        layout.FindAll("nav.bottomnav > *").Select(t => t.TextContent.Trim()).Should().Equal("Home", "Tables", "Orders", "New order", "More");
        layout.FindAll("nav.headnav").Should().BeEmpty("a waiter has no kitchen header");
        CurrentItems(layout, "nav.bottomnav").Should().Equal(new[] { current }, $"on {route} only {current} is marked");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Theory]
    [InlineData("kitchen", "Kitchen")]
    [InlineData("kitchen/completed", "Completed")]
    [InlineData("kitchen/station", "Station")]
    public async Task Kitchen_Header_MarksOnlyTheScreenShown_AndHasNoBottomBar(string route, string current)
    {
        await SignInAsync(Roles.Kitchen, Permissions.KitchenOperate);
        var layout = Layout(route);

        layout.Find(".shell").ClassList.Should().Contain("kitchen");
        layout.FindAll("nav.bottomnav").Should().BeEmpty();
        layout.FindAll("nav.headnav a").Select(a => a.GetAttribute("href")).Should().Equal("kitchen", "kitchen/completed", "kitchen/station", "settings");
        layout.FindAll("nav.headnav a").Where(a => a.GetAttribute("aria-current") == "page").Select(a => a.TextContent.Trim()).Should().Equal(current);
        layout.FindAll("[data-testid=route-denied]").Should().BeEmpty();
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Theory]
    [InlineData("kitchen", "kitchen")]
    [InlineData("tables", "waiter")]
    [InlineData("my-orders", "waiter")]
    public async Task Manager_OnAndroid_GetsTheBarOfTheScreen_WithItsCurrentItemMarked(string route, string shell)
    {
        await SignInAsync(Roles.Manager, Permissions.TablesView, Permissions.KitchenOperate, Permissions.OrdersCreate);
        var layout = Layout(route);

        layout.Find(".shell").ClassList.Should().Contain(shell);
        var nav = shell == "kitchen" ? "nav.headnav" : "nav.bottomnav";
        layout.FindAll(nav).Should().HaveCount(1);
        layout.FindAll($"{nav} [aria-current=page]").Should().HaveCount(1);
        layout.FindAll("[data-testid=route-denied]").Should().BeEmpty();
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }
}
