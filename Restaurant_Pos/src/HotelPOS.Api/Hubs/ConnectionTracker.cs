using System.Collections.Concurrent;
using HotelPOS.Application.Common.Interfaces;
using Microsoft.AspNetCore.SignalR;

namespace HotelPOS.Api.Hubs;

public sealed record HubConnectionInfo(
    string ConnectionId,
    int UserId,
    string UserName,
    IReadOnlyList<string> Roles,
    Guid? DeviceId,
    string? DeviceName,
    DateTime ConnectedAtUtc);

public sealed class ConnectionTracker : IOnlineDeviceTracker
{
    // Long enough for a ServerNotice written just before the abort to reach the client on a LAN.
    private static readonly TimeSpan NoticeGrace = TimeSpan.FromMilliseconds(500);

    private readonly ConcurrentDictionary<string, (HubConnectionInfo Info, HubCallerContext Context)> _connections = new();

    // SEC-002: the role/permission/station groups each connection was put into, so a permission change can move it.
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _groups = new();

    public int Count => _connections.Count;

    public void Add(HubConnectionInfo info, HubCallerContext context) => _connections[info.ConnectionId] = (info, context);

    public HubConnectionInfo? Remove(string connectionId)
    {
        _groups.TryRemove(connectionId, out _);
        return _connections.TryRemove(connectionId, out var entry) ? entry.Info : null;
    }

    public void TrackGroup(string connectionId, string group) =>
        _groups.GetOrAdd(connectionId, _ => new ConcurrentDictionary<string, byte>())[group] = 0;

    public void UntrackGroup(string connectionId, string group)
    {
        if (_groups.TryGetValue(connectionId, out var groups))
        {
            groups.TryRemove(group, out _);
        }
    }

    public IReadOnlyCollection<string> GroupsOf(string connectionId) =>
        _groups.TryGetValue(connectionId, out var groups) ? groups.Keys.ToList() : Array.Empty<string>();

    public IReadOnlyList<string> ConnectionIdsOf(int userId) =>
        _connections.Values.Where(e => e.Info.UserId == userId).Select(e => e.Info.ConnectionId).ToList();

    public IReadOnlyCollection<HubConnectionInfo> Snapshot() => _connections.Values.Select(e => e.Info).ToList();

    public IReadOnlySet<Guid> OnlineDeviceIds() =>
        _connections.Values.Where(e => e.Info.DeviceId is not null).Select(e => e.Info.DeviceId!.Value).ToHashSet();

    public bool IsDeviceOnline(Guid deviceId) =>
        _connections.Values.Any(e => e.Info.DeviceId == deviceId);

    public Task<int> DisconnectDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        AbortAsync(e => e.DeviceId == deviceId, cancellationToken);

    public Task<int> DisconnectUserAsync(int userId, CancellationToken cancellationToken = default) =>
        AbortAsync(e => e.UserId == userId, cancellationToken);

    private async Task<int> AbortAsync(Func<HubConnectionInfo, bool> match, CancellationToken cancellationToken)
    {
        var targets = _connections.Values.Where(e => match(e.Info)).Select(e => e.Context).ToList();
        if (targets.Count == 0)
        {
            return 0;
        }

        await Task.Delay(NoticeGrace, cancellationToken);
        foreach (var context in targets)
        {
            context.Abort();
        }

        return targets.Count;
    }
}
