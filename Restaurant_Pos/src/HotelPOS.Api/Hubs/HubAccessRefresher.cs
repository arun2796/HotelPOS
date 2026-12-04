using HotelPOS.Application.Security;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.SignalR;

namespace HotelPOS.Api.Hubs;

// SEC-002: when a role's permissions or a user's roles change, the user's cached access is dropped and every open hub connection
// of that user is moved into the role/permission groups the NEW access allows (and out of the ones it no longer allows), so a
// revoked permission stops the event stream immediately instead of at the next reconnect. Station groups are left when the
// user can no longer watch the kitchen board.
public sealed class HubAccessRefresher : IAccessChangeNotifier
{
    private readonly ConnectionTracker _tracker;
    private readonly IHubContext<RestaurantHub> _hub;
    private readonly IUserAccessCache _cache;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<HubAccessRefresher> _logger;

    public HubAccessRefresher(
        ConnectionTracker tracker,
        IHubContext<RestaurantHub> hub,
        IUserAccessCache cache,
        IServiceScopeFactory scopes,
        ILogger<HubAccessRefresher> logger)
    {
        _tracker = tracker;
        _hub = hub;
        _cache = cache;
        _scopes = scopes;
        _logger = logger;
    }

    public async Task UsersChangedAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default)
    {
        foreach (var userId in userIds.Distinct())
        {
            _cache.Forget(userId);
            try
            {
                var connections = _tracker.ConnectionIdsOf(userId);
                if (connections.Count == 0)
                {
                    continue;
                }

                using var scope = _scopes.CreateScope();
                var state = await scope.ServiceProvider.GetRequiredService<IUserAccessResolver>().GetAsync(userId, cancellationToken);
                foreach (var connectionId in connections)
                {
                    await SyncAsync(connectionId, state, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                // The cache is already dropped, so REST is correct; the groups catch up at the next reconnect.
                _logger.LogWarning(ex, "Could not refresh the hub groups of user {UserId}", userId);
            }
        }
    }

    private async Task SyncAsync(string connectionId, UserAccessState state, CancellationToken cancellationToken)
    {
        var permissions = state.Permissions ?? Array.Empty<string>();
        var roles = state.Roles ?? Array.Empty<string>();
        var current = _tracker.GroupsOf(connectionId);
        var stationBound = current.Any(g => g.StartsWith("station:", StringComparison.Ordinal));

        var desired = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            // A kitchen screen bound to a station stays out of the all-stations kitchen group (RestaurantHub.JoinStation).
            if (!(stationBound && string.Equals(role, Roles.Kitchen, StringComparison.OrdinalIgnoreCase)))
            {
                desired.Add(HubGroups.Role(role));
            }
        }

        foreach (var permission in permissions)
        {
            desired.Add(HubGroups.Permission(permission));
        }

        var mayWatchKitchen = permissions.Contains(Permissions.KitchenView) || permissions.Contains(Permissions.KitchenOperate);
        foreach (var group in current)
        {
            var managed = group.StartsWith("role:", StringComparison.Ordinal) || group.StartsWith("perm:", StringComparison.Ordinal);
            var station = group.StartsWith("station:", StringComparison.Ordinal);
            if ((managed && !desired.Contains(group)) || (station && !mayWatchKitchen))
            {
                // Untracked first: events go to the tracker's connection set, so the stream stops before the group is left.
                _tracker.UntrackGroup(connectionId, group);
                await _hub.Groups.RemoveFromGroupAsync(connectionId, group, cancellationToken);
            }
        }

        foreach (var group in desired.Where(g => !current.Contains(g)))
        {
            _tracker.TrackGroup(connectionId, group);
            await _hub.Groups.AddToGroupAsync(connectionId, group, cancellationToken);
        }
    }
}
