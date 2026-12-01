using HotelPOS.Contracts.Realtime;
using Microsoft.AspNetCore.SignalR.Client;

namespace HotelPOS.Api.Tests.Support;

internal static class HubConnectionExtensions
{
    /// <summary>StartAsync returns when the handshake is done, which can be before the server finished OnConnectedAsync
    /// (joining the role/user/device groups). The hub dispatches calls only after that, so one round trip guarantees the
    /// connection receives every event published from here on — without it these tests lose events under load.</summary>
    public static async Task StartReadyAsync(this HubConnection connection)
    {
        await connection.StartAsync();
        await connection.InvokeAsync<DateTime>(HubMethods.Ping);
    }
}
