using HotelPOS.Api.Hubs;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Api.Tests;

public class HubTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public HubTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Connect_WithValidToken_Succeeds_AndPingReturnsServerTime()
    {
        var login = await _factory.LoginAsync("kitchen1", ApiFactory.DemoPassword, deviceName: "KITCHEN-01");
        await using var connection = _factory.CreateHubConnection(login.AccessToken);

        await connection.StartAsync();
        var serverTime = await connection.InvokeAsync<DateTime>(HubMethods.Ping);

        connection.State.Should().Be(HubConnectionState.Connected);
        serverTime.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        var tracker = _factory.Services.GetRequiredService<ConnectionTracker>();
        tracker.IsDeviceOnline(login.DeviceId!.Value).Should().BeTrue();
    }

    [Fact]
    public async Task Connect_WithoutToken_IsRejected()
    {
        await using var connection = _factory.CreateHubConnection(accessToken: null);

        var act = () => connection.StartAsync();

        await act.Should().ThrowAsync<HttpRequestException>();
    }

    [Fact]
    public async Task Disconnect_RemovesThePresenceEntry()
    {
        var login = await _factory.LoginAsync("cashier1", ApiFactory.DemoPassword, deviceName: "BILLING-01");
        var connection = _factory.CreateHubConnection(login.AccessToken);
        await connection.StartAsync();

        await connection.DisposeAsync();

        var tracker = _factory.Services.GetRequiredService<ConnectionTracker>();
        await WaitUntilAsync(() => !tracker.IsDeviceOnline(login.DeviceId!.Value));
        tracker.IsDeviceOnline(login.DeviceId!.Value).Should().BeFalse();
    }

    [Theory]
    [InlineData("waiter1", "WAITER-01")]
    [InlineData("cashier1", "BILLING-01")]
    public async Task JoinOrLeaveStation_ByARoleOutsideTheKitchenBoard_IsRefused(string username, string deviceName)
    {
        var login = await _factory.LoginAsync(username, ApiFactory.DemoPassword, deviceName: deviceName);
        await using var connection = _factory.CreateHubConnection(login.AccessToken);
        await connection.StartAsync();

        var join = () => connection.InvokeAsync(HubMethods.JoinStation, 1);
        var leave = () => connection.InvokeAsync(HubMethods.LeaveStation, 1);

        (await join.Should().ThrowAsync<HubException>()).WithMessage("*permission*");
        await leave.Should().ThrowAsync<HubException>();
    }

    [Theory]
    [InlineData("kitchen1", "KITCHEN-01")]
    [InlineData("manager1", "MANAGER-01")]
    public async Task JoinAndLeaveStation_ByKitchenBoardRoles_Succeeds(string username, string deviceName)
    {
        var login = await _factory.LoginAsync(username, ApiFactory.DemoPassword, deviceName: deviceName);
        await using var connection = _factory.CreateHubConnection(login.AccessToken);
        await connection.StartAsync();

        await connection.InvokeAsync(HubMethods.JoinStation, 1);
        await connection.InvokeAsync(HubMethods.LeaveStation, 1);

        connection.State.Should().Be(HubConnectionState.Connected);
    }

    // An audience that names the same connection through its role, a permission, its user AND its device must still deliver the
    // event once: SignalR sends one copy per group, so the notifier targets the union of connections instead (duplicate-delivery fix).
    [Fact]
    public async Task Publish_ToAnAudienceTheConnectionMatchesSeveralWays_DeliversOneCopy_AndOthersGetNone()
    {
        var manager = await _factory.LoginAsync("manager1", ApiFactory.DemoPassword, deviceName: "ADMIN-DUP");
        var waiter = await _factory.LoginAsync("waiter1", ApiFactory.DemoPassword, deviceName: "WAITER-DUP");
        await using var managerHub = _factory.CreateHubConnection(manager.AccessToken);
        await using var waiterHub = _factory.CreateHubConnection(waiter.AccessToken);
        var managerCopies = new List<long?>();
        var waiterCopies = 0;
        var managerMarks = SyncMarkWatcher.Attach(managerHub);
        var waiterMarks = SyncMarkWatcher.Attach(waiterHub);
        managerHub.On<PrintFailedEvent>(HubEvents.PrintFailed, e => { lock (managerCopies) { managerCopies.Add(e.Sequence); } });
        waiterHub.On<PrintFailedEvent>(HubEvents.PrintFailed, _ => Interlocked.Increment(ref waiterCopies));
        await managerHub.StartReadyAsync();
        await waiterHub.StartReadyAsync();

        var notifier = _factory.Services.GetRequiredService<HotelPOS.Application.Common.Interfaces.IRealtimeNotifier>();
        await notifier.PublishAsync(
            HubEvents.PrintFailed,
            new PrintFailedEvent { EntityId = 1, Error = "x" },
            new HotelPOS.Application.Common.Interfaces.RealtimeAudience
            {
                Roles = new[] { Roles.Manager },
                Permissions = new[] { Permissions.DevicesManage },
                UserIds = new[] { manager.User.Id },
                DeviceIds = new[] { manager.DeviceId!.Value },
            });

        var sequence = _factory.Services.GetRequiredService<RealtimeSequencer>().Last;
        (await managerMarks.WaitForAsync(sequence)).Should().BeTrue();
        (await waiterMarks.WaitForAsync(sequence)).Should().BeTrue();
        lock (managerCopies)
        {
            managerCopies.Should().ContainSingle("one event is one delivery per connection, however many target groups it is in");
            managerCopies[0].Should().Be(sequence);
        }

        waiterCopies.Should().Be(0, "a connection outside every target group still receives nothing");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 50 && !condition(); i++)
        {
            await Task.Delay(100);
        }
    }
}
