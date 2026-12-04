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

    // Duplicate-delivery fix: the distinct connections that are in ANY of the given groups. SignalR sends one copy per group, so an
    // event aimed at several groups (role + permission + user ...) reached a connection in two of them twice; sending to this set
    // (Clients.Clients) delivers once per connection. The tracker is the source of truth for membership: every group is tracked
    // before the connection is added to it and untracked before it is removed.
    public IReadOnlyList<string> ConnectionIdsInAny(IReadOnlyCollection<string> groups)
    {
        if (groups.Count == 0)
        {
            return Array.Empty<string>();
        }

        var wanted = groups as ISet<string> ?? new HashSet<string>(groups, StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var (connectionId, memberships) in _groups)
        {
            foreach (var group in memberships.Keys)
            {
                if (wanted.Contains(group))
                {
                    result.Add(connectionId);
                    break;
                }
            }
        }

        return result;
    }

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
