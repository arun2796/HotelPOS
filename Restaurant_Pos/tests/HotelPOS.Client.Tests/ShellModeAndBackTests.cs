using System.Net;
using System.Net.Http.Json;
using Bunit;
using FluentAssertions;
using HotelPOS.Client.Layout;
using HotelPOS.Client.Pages.Kitchen;
using HotelPOS.Client.Services;
using HotelPOS.Client.Shared;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Phase 15 / 17 (AND-006, AND-007): the shell chrome follows the screen, a screen the permissions do not cover is refused with
/// "Not available for your role", and hardware Back closes the top sheet or menu before it leaves the page.
/// </summary>
public sealed class ShellModeAndBackTests : TestContext
{
    private readonly FakeBrowserStorage _storage = new();
    private int _backClosed;

    public ShellModeAndBackTests()
    {
        DefaultWaitTimeout = TimeSpan.FromSeconds(15);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private sealed class EmptyApi : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(ApiResponse.Ok(new List<string>()), options: PosJson.Options) });
    }

    private async Task<WebAuthState> SignInAsync(string[] roles, params string[] permissions)
    {
        var transport = Substitute.For<ISessionTransport>();
        transport.SignInAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(new LoginResponse
        {
            AccessToken = "a",
            AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            User = new CurrentUserDto { Id = 7, Username = "u", DisplayName = "Asha Rao", Roles = roles, Permissions = permissions },
        }, HttpStatusCode.OK));
        var host = new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") };
        var auth = new WebAuthState(transport, host);
        (await auth.SignInAsync("u", "x", "WEB-1", DeviceType.Waiter)).Success.Should().BeTrue();
        Services.AddSingleton<IClientHost>(host);
        Services.AddSingleton(auth);
        Services.AddSingleton(new WebApiClient(new HttpClient(new EmptyApi()), host, auth));
        Services.AddSingleton<WaiterApi>();
        Services.AddSingleton<DeviceIdentity>();
        Services.AddSingleton<IBrowserStorage>(_storage);
        Services.AddSingleton(Substitute.For<IAlertSignal>());
        Services.AddSingleton<WebRealtimeClient>();
        Services.AddSingleton<ShellState>();
        Services.AddSingleton<ToastService>();
        Services.AddSingleton<NotificationCenter>();
        Services.AddSingleton<NotificationPreferences>();
        Services.AddSingleton<NotificationRouter>();
        return auth;
    }

    private IRenderedComponent<MainLayout> Layout(string route)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(route);
        return RenderComponent<MainLayout>(p => p.Add(c => c.Body, (RenderFragment)(b => b.AddContent(0, "page-body"))));
    }

    private static WebAuthState FakeAuth(string[] roles, params string[] permissions)
    {
        var transport = Substitute.For<ISessionTransport>();
        transport.SignInAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(new LoginResponse
        {
            AccessToken = "a",
            AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            User = new CurrentUserDto { Id = 1, Username = "u", DisplayName = "U", Roles = roles, Permissions = permissions },
        }, HttpStatusCode.OK));
        var auth = new WebAuthState(transport, new FakeClientHost { ServerBase = new Uri("http://127.0.0.1:1/") });
        auth.SignInAsync("u", "x", "WEB-1", DeviceType.Waiter).GetAwaiter().GetResult();
        return auth;
    }

    // ---- the pure rules ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("kitchen", ShellMode.Kitchen)]
    [InlineData("kitchen/completed?x=1", ShellMode.Kitchen)]
    [InlineData("home", ShellMode.Waiter)]
    [InlineData("tables/5/order", ShellMode.Waiter)]
    [InlineData("my-orders", ShellMode.Waiter)]
    [InlineData("orders/new?type=takeaway", ShellMode.Waiter)]
    [InlineData("settings", ShellMode.None)]
    [InlineData("menu-admin", ShellMode.None)]
    public void EveryRoute_BelongsToOneFamily(string route, ShellMode family) => ShellModes.FamilyOf(route).Should().Be(family);

    [Fact]
    public void AManagerWithBothPermissions_GetsTheChromeOfTheScreenShown_AndNeutralPagesKeepTheLastShell()
    {
        var manager = FakeAuth(new[] { Roles.Manager }, Permissions.TablesView, Permissions.KitchenOperate);

        ShellModes.ForRoute(manager, "kitchen", ShellMode.Waiter).Should().Be(ShellMode.Kitchen);
        ShellModes.ForRoute(manager, "tables", ShellMode.Kitchen).Should().Be(ShellMode.Waiter);
        ShellModes.ForRoute(manager, "settings", ShellMode.Kitchen).Should().Be(ShellMode.Kitchen, "Settings keeps the shell the user came from");
        ShellModes.ForRoute(manager, "settings", ShellMode.Waiter).Should().Be(ShellMode.Waiter);
        ShellModes.ForRoute(manager, "settings", ShellMode.None).Should().Be(ShellModes.For(manager));
    }

    [Fact]
    public void ARouteTheUserMayNotUse_DoesNotChangeTheirShell()
    {
        var waiter = FakeAuth(new[] { Roles.Waiter }, Permissions.TablesView);

        ShellModes.ForRoute(waiter, "kitchen", ShellMode.Waiter).Should().Be(ShellMode.Waiter);
        ShellModes.MayOpen(waiter, "kitchen").Should().BeFalse();
        ShellModes.MayOpen(waiter, "tables").Should().BeTrue();
        ShellModes.MayOpen(waiter, "settings").Should().BeTrue("neutral pages are open to any signed-in user");
    }

    [Theory]
    [InlineData(Permissions.MenuManage, true)]
    [InlineData(Permissions.ImportRun, true)]
    [InlineData(Permissions.BillingSetupManage, true)]
    [InlineData(Permissions.MenuStationsManage, true)]
    [InlineData(Permissions.TablesView, false)]
    public void MenuAdmin_IsOpenOnlyToTheFourMenuSetupPermissions(string permission, bool allowed) =>
        ShellModes.MayOpen(FakeAuth(new[] { Roles.Waiter }, permission), "menu-admin").Should().Be(allowed);

    [Fact]
    public void ACook_IsNotOfferedTheFloor_UnlessTheRoleHasTheWaiterWorkspace()
    {
        var cook = FakeAuth(new[] { Roles.Kitchen }, Permissions.KitchenOperate, Permissions.TablesView);
        var cookWithFloor = FakeAuth(new[] { Roles.Kitchen }, Permissions.KitchenOperate, Permissions.TablesView, Permissions.WaiterWorkspace);
        var waiter = FakeAuth(new[] { Roles.Waiter }, Permissions.TablesView);

        ShellModes.For(cook).Should().Be(ShellMode.Kitchen);
        ShellModes.CanSwitchTo(cook, ShellMode.Waiter).Should().BeFalse();
        ShellModes.CanSwitchTo(cookWithFloor, ShellMode.Waiter).Should().BeTrue();
        ShellModes.CanSwitchTo(waiter, ShellMode.Kitchen).Should().BeFalse();
        ShellModes.CanSwitchTo(waiter, ShellMode.Waiter).Should().BeTrue();
    }

    // ---- the shell in bUnit ------------------------------------------------------------------------------------

    [Fact]
    public async Task AWaiterOnTheKitchenRoute_SeesNotAvailable_NotThePage_AndALinkHome()
    {
        await SignInAsync(new[] { Roles.Waiter }, Permissions.TablesView, Permissions.OrdersCreate);
        var layout = Layout("kitchen");

        layout.Find("[data-testid=route-denied]").TextContent.Should().Contain("Not available for your role");
        layout.Markup.Should().NotContain("page-body", "the denied screen replaces the page");
        layout.Find("[data-testid=route-denied-home]").GetAttribute("href").Should().Be("home");
        layout.Find(".shell").ClassList.Should().Contain("waiter", "the user's own shell stays");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task AKitchenUserOnAFloorRoute_IsRefused_AndSentToTheKitchen()
    {
        await SignInAsync(new[] { Roles.Kitchen }, Permissions.KitchenOperate);
        var layout = Layout("tables");

        layout.Find("[data-testid=route-denied]").Should().NotBeNull();
        layout.Find("[data-testid=route-denied-home]").GetAttribute("href").Should().Be("kitchen");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task AManagerFollowsTheScreen_KitchenRouteDrawsTheKitchenBar_FloorRouteTheWaiterBar()
    {
        await SignInAsync(new[] { Roles.Manager }, Permissions.TablesView, Permissions.KitchenOperate);

        var kitchen = Layout("kitchen");
        kitchen.Find(".shell").ClassList.Should().Contain("kitchen");
        kitchen.FindAll("nav.headnav").Should().HaveCount(1);
        kitchen.FindAll("nav.bottomnav").Should().BeEmpty();
        kitchen.FindAll("[data-testid=route-denied]").Should().BeEmpty();

        var floor = Layout("tables");
        floor.Find(".shell").ClassList.Should().Contain("waiter");
        floor.FindAll("nav.bottomnav").Should().HaveCount(1);
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Fact]
    public async Task ANeutralPage_KeepsTheShellTheUserCameFrom()
    {
        await SignInAsync(new[] { Roles.Manager }, Permissions.TablesView, Permissions.KitchenOperate);
        Layout("kitchen").Find(".shell").ClassList.Should().Contain("kitchen");

        Layout("settings").Find(".shell").ClassList.Should().Contain("kitchen", "Settings opened from the kitchen keeps the kitchen chrome");
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Theory]
    [InlineData(Permissions.KitchenOperate, true)]
    [InlineData(Permissions.TablesOperate, false)]
    public async Task TheMoreSheet_OffersTheKitchenView_OnlyToAKitchenOperator(string extraPermission, bool offered)
    {
        await SignInAsync(new[] { Roles.Manager }, Permissions.TablesView, extraPermission);
        var layout = Layout("tables");

        await layout.InvokeAsync(() => layout.Find("button[aria-label=Profile]").Click());

        layout.FindAll("[data-testid=more-kitchen]").Should().HaveCount(offered ? 1 : 0);
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    [Theory]
    [InlineData(Permissions.MenuManage, true)]
    [InlineData(Permissions.BillingSetupManage, true)]
    [InlineData(Permissions.MenuStationsManage, true)]
    [InlineData(Permissions.TablesOperate, false)]
    public async Task TheMoreSheet_OffersMenuSetup_OnlyWithAMenuSetupPermission(string extraPermission, bool offered)
    {
        await SignInAsync(new[] { Roles.Manager }, Permissions.TablesView, extraPermission);
        var layout = Layout("tables");

        await layout.InvokeAsync(() => layout.Find("button[aria-label=Profile]").Click());

        layout.FindAll("[data-testid=more-menu-admin]").Should().HaveCount(offered ? 1 : 0);
        await Services.GetRequiredService<WebRealtimeClient>().StopAsync();
    }

    // ---- Back stack --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Back_ClosesTheTopLayerFirst_ThenReportsNothingLeft()
    {
        var shell = new ShellState();
        var closed = new List<string>();
        using var first = shell.PushBack(() => { closed.Add("first"); return Task.CompletedTask; });
        shell.PushBack(() => { closed.Add("second"); return Task.CompletedTask; });
        shell.BackDepth.Should().Be(2);

        (await shell.HandleBackAsync()).Should().BeTrue();
        (await shell.HandleBackAsync()).Should().BeTrue();
        (await shell.HandleBackAsync()).Should().BeFalse("with nothing open, Back walks the page history");

        closed.Should().Equal("second", "first");
        shell.BackDepth.Should().Be(0);
    }

    [Fact]
    public async Task ADisposedLayer_IsNoLongerOnTheBackStack()
    {
        var shell = new ShellState();
        shell.PushBack(() => { _backClosed++; return Task.CompletedTask; }).Dispose();

        (await shell.HandleBackAsync()).Should().BeFalse();
        _backClosed.Should().Be(0);
    }

    [Fact]
    public async Task AnOpenBottomSheet_IsOnTheBackStack_AndBackClosesIt()
    {
        var shell = new ShellState();
        Services.AddSingleton(shell);
        var closed = false;
        var sheet = RenderComponent<BottomSheet>(p => p
            .Add(c => c.Open, true).Add(c => c.Title, "Test sheet")
            .Add(c => c.OnClose, EventCallback.Factory.Create(this, () => closed = true)));
        shell.BackDepth.Should().Be(1);
        sheet.FindAll(".bsheet").Should().HaveCount(1);

        (await shell.HandleBackAsync()).Should().BeTrue();

        closed.Should().BeTrue("Back closed the sheet instead of leaving the page");
        shell.BackDepth.Should().Be(0);
    }

    [Fact]
    public async Task TheKitchenOverflowMenu_IsOnTheBackStack_AndBackClosesIt()
    {
        await SignInAsync(new[] { Roles.Kitchen }, Permissions.KitchenOperate);
        var shell = Services.GetRequiredService<ShellState>();
        var header = RenderComponent<KitchenHeader>();
        header.FindAll("[data-testid=kds-menu]").Should().BeEmpty();

        await header.InvokeAsync(() => header.Find("button[aria-label=More]").Click());
        header.FindAll("[data-testid=kds-menu]").Should().HaveCount(1);
        shell.BackDepth.Should().Be(1);

        (await shell.HandleBackAsync()).Should().BeTrue();

        header.WaitForAssertion(() => header.FindAll("[data-testid=kds-menu]").Should().BeEmpty());
        shell.BackDepth.Should().Be(0);
    }

    [Fact]
    public async Task TheKitchenSearchBox_ShowsTheSearchText_NotTheWordSearch()
    {
        // FPG-UIANDROID: the header passed the literal "Search" as the box's value, so a kitchen phone showed a box already filled with that word.
        await SignInAsync(new[] { Roles.Kitchen }, Permissions.KitchenOperate);
        var header = RenderComponent<KitchenHeader>(p => p.Add(x => x.Stations, new List<StationDto>()));

        header.Find("input[type=search]").GetAttribute("value").Should().BeNullOrEmpty();
        header.FindAll(".search-clear").Should().BeEmpty("an empty search needs no clear button");

        header.SetParametersAndRender(p => p.Add(x => x.Search, "T05"));

        header.Find("input[type=search]").GetAttribute("value").Should().Be("T05");
    }

    [Fact]
    public async Task TheKitchenMenu_OffersTheWaiterView_OnlyWhenTheRoleMaySwitch()
    {
        await SignInAsync(new[] { Roles.Manager }, Permissions.KitchenOperate, Permissions.TablesView, Permissions.WaiterWorkspace);
        var header = RenderComponent<KitchenHeader>();

        await header.InvokeAsync(() => header.Find("button[aria-label=More]").Click());

        header.FindAll("[data-testid=kds-menu-waiter]").Should().HaveCount(1);
    }
}
