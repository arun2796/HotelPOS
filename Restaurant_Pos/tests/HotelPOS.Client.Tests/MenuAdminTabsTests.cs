using System.Net;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Pages.Admin;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Phase 11 / 12 (menu setup on the phone): the tabs a user sees follow their permissions: Dishes and Options need menu.manage, Taxes
/// billing.setup.manage, Stations menu.stations.manage, Import import.run. A tab the user may not use is not drawn and its calls are never made.
/// </summary>
public sealed class MenuAdminTabsTests : TestContext
{
    public MenuAdminTabsTests()
    {
        DefaultWaitTimeout = TimeSpan.FromSeconds(15);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private async Task<(IRenderedComponent<MenuAdminPage> Page, WaiterScreensTests.RouteHandler Handler)> RenderAsync(params string[] permissions)
    {
        var transport = Substitute.For<ISessionTransport>();
        transport.SignInAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(new LoginResponse
        {
            AccessToken = "a",
            AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            User = new CurrentUserDto { Id = 4, Username = "m", DisplayName = "Mina", Roles = new[] { Roles.Manager }, Permissions = permissions },
        }, HttpStatusCode.OK));
        var host = new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") };
        var auth = new WebAuthState(transport, host);
        await auth.SignInAsync("m", "x", "WEB-1", DeviceType.Waiter);
        var handler = new WaiterScreensTests.RouteHandler { Respond = _ => new List<object>() };
        Services.AddSingleton<IClientHost>(host);
        Services.AddSingleton(auth);
        Services.AddSingleton(new WebApiClient(new HttpClient(handler), host, auth));
        Services.AddSingleton<MenuAdminApi>();
        Services.AddSingleton<KitchenApi>();
        Services.AddSingleton<IFileHost, NoFileHost>();
        Services.AddSingleton<IBrowserStorage>(new FakeBrowserStorage());
        Services.AddSingleton(Substitute.For<IAlertSignal>());
        Services.AddSingleton<DeviceIdentity>();
        Services.AddSingleton<WebRealtimeClient>();
        Services.AddSingleton<ShellState>();
        Services.AddSingleton<ToastService>();
        var page = RenderComponent<MenuAdminPage>();
        await Task.Delay(300);
        return (page, handler);
    }

    private static string[] Tabs(IRenderedComponent<MenuAdminPage> page) => page.FindAll(".tabs .tab").Select(t => t.TextContent.Trim()).ToArray();

    [Theory]
    [InlineData(new[] { Permissions.MenuManage }, new[] { "Dishes", "Options" })]
    [InlineData(new[] { Permissions.BillingSetupManage }, new[] { "Taxes" })]
    [InlineData(new[] { Permissions.MenuStationsManage }, new[] { "Stations" })]
    [InlineData(new[] { Permissions.ImportRun }, new[] { "Import" })]
    [InlineData(new[] { Permissions.MenuManage, Permissions.BillingSetupManage, Permissions.MenuStationsManage, Permissions.ImportRun }, new[] { "Dishes", "Options", "Taxes", "Stations", "Import" })]
    public async Task TheTabs_FollowThePermissions(string[] permissions, string[] expected)
    {
        var (page, _) = await RenderAsync(permissions);

        Tabs(page).Should().Equal(expected);
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task WithNoMenuSetupPermission_ThePageRefuses_AndMakesNoCall()
    {
        var (page, handler) = await RenderAsync(Permissions.TablesView);

        page.Find(".banner.error").TextContent.Should().Contain("do not have access");
        page.FindAll(".tabs").Should().BeEmpty();
        handler.Calls.Should().BeEmpty();
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task ATaxesOnlyUser_OpensOnTheTaxes_AndNeverReadsTheDishes()
    {
        var (page, handler) = await RenderAsync(Permissions.BillingSetupManage);

        page.FindAll("[data-testid=tax-setup]").Should().HaveCount(1, "the first allowed tab opens, not Dishes");
        page.FindAll("[data-testid=menu-new]").Should().BeEmpty();
        handler.Calls.Should().NotContain(c => c.Contains("/api/menu-items", StringComparison.Ordinal) || c.Contains("/api/categories", StringComparison.Ordinal));
        handler.Calls.Should().Contain(c => c.Contains("/api/taxes", StringComparison.Ordinal));
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Theory]
    [InlineData("Options", "option-setup")]
    [InlineData("Taxes", "tax-setup")]
    [InlineData("Stations", "station-setup")]
    public async Task EachTab_ShowsItsOwnPanel(string tab, string panel)
    {
        var (page, _) = await RenderAsync(Permissions.MenuManage, Permissions.BillingSetupManage, Permissions.MenuStationsManage);

        await page.InvokeAsync(() => page.FindAll(".tabs .tab").Single(t => t.TextContent.Trim() == tab).Click());

        page.WaitForAssertion(() => page.FindAll($"[data-testid={panel}]").Should().HaveCount(1));
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task TheDishesTab_OffersNewDish_OnlyToMenuManage()
    {
        var (page, _) = await RenderAsync(Permissions.MenuManage);

        page.FindAll("[data-testid=menu-new]").Should().HaveCount(1);
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }
}
