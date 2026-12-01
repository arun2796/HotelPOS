using HotelPOS.Api.Hubs;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Realtime;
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 50 && !condition(); i++)
        {
            await Task.Delay(100);
        }
    }
}
