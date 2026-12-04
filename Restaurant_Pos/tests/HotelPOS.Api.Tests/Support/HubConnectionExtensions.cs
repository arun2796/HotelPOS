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

/// <summary>Deterministic "everything published so far has been delivered" barrier (Phase 17 sync marks). After each event the
/// server sends a SyncMark to every connection on the same connection stream, after all copies of the event, so a mark at or
/// beyond an event's sequence proves no further copy of that event (or an earlier one) is still on its way. Replaces fixed
/// delays, which lose late events on a slow machine.</summary>
internal sealed class SyncMarkWatcher
{
    private long _highest;

    public static SyncMarkWatcher Attach(HubConnection connection)
    {
        var watcher = new SyncMarkWatcher();
        connection.On<SyncMarkEvent>(HubEvents.SyncMark, mark =>
        {
            long seen;
            while (mark.Sequence > (seen = Interlocked.Read(ref watcher._highest))
                   && Interlocked.CompareExchange(ref watcher._highest, mark.Sequence, seen) != seen)
            {
            }
        });
        return watcher;
    }

    public long Highest => Interlocked.Read(ref _highest);

    public static async Task<bool> PollAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(20);
        }

        return true;
    }

    /// <summary>Waits (bounded) until a mark with at least this sequence has arrived.</summary>
    public Task<bool> WaitForAsync(long sequence, TimeSpan? timeout = null) => PollAsync(() => Highest >= sequence, timeout);
}
