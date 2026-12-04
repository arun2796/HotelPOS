using System.Globalization;
using System.Security.Claims;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Security;
using HotelPOS.Application.Features.Devices.Commands;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Api.Hubs;

[Authorize]
public sealed class RestaurantHub : Hub
{
    private readonly ConnectionTracker _tracker;
    private readonly ISender _sender;
    private readonly IAppDbContext _db;
    private readonly IRealtimeNotifier _realtime;
    private readonly ILogger<RestaurantHub> _logger;
    private readonly RealtimeSequencer? _sequencer;
    private readonly HotelPOS.Application.Security.IUserAccessResolver _access;

    public RestaurantHub(
        ConnectionTracker tracker,
        ISender sender,
        IAppDbContext db,
        IRealtimeNotifier realtime,
        ILogger<RestaurantHub> logger,
        HotelPOS.Application.Security.IUserAccessResolver access,
        RealtimeSequencer? sequencer = null)
    {
        _sequencer = sequencer;
        _tracker = tracker;
        _sender = sender;
        _db = db;
        _realtime = realtime;
        _logger = logger;
        _access = access;
    }

    public override async Task OnConnectedAsync()
    {
        var user = Context.User!;
        var userId = int.Parse(user.FindFirstValue(PosClaimTypes.Subject)!, CultureInfo.InvariantCulture);
        var roles = user.FindAll(PosClaimTypes.Role).Select(c => c.Value).ToList();
        var deviceId = Guid.TryParse(user.FindFirstValue(PosClaimTypes.DeviceId), out var id) ? id : (Guid?)null;
        var deviceName = user.FindFirstValue(PosClaimTypes.DeviceName);
        var deviceWasOnline = deviceId is { } known && _tracker.IsDeviceOnline(known);

        // Tracked before the device check: a deactivation that commits after the check below still finds this
        // connection in the tracker and closes it, so no connection slips through between the two.
        _tracker.Add(
            new HubConnectionInfo(
                Context.ConnectionId,
                userId,
                user.FindFirstValue(PosClaimTypes.Name) ?? string.Empty,
                roles,
                deviceId,
                deviceName,
                DateTime.UtcNow),
            Context);

        var deviceRow = deviceId is { } deviceKey ? await _db.Devices.FirstOrDefaultAsync(d => d.Id == deviceKey) : null;
        if (deviceRow is { IsActive: false })
        {
            var device = deviceRow.Id;
            _tracker.Remove(Context.ConnectionId);
            _logger.LogWarning("Deactivated device {DeviceId} attempted to connect to the hub; connection refused", device);
            Context.Abort();
            return;
        }

        // Phase 12 gap (SEC-001): a client that sends X-Device-Secret on the handshake must send the one its terminal was enrolled
        // with. A missing header is still accepted (the Android realtime client does not send it yet); the token's device claim was
        // itself issued only against id + secret at sign-in.
        if (deviceRow is { HasSecret: true } enrolled
            && Context.GetHttpContext()?.Request.Headers[PosHeaders.DeviceSecret].ToString() is { Length: > 0 } presented
            && !HotelPOS.Application.Features.Devices.DeviceSecrets.Matches(enrolled, presented))
        {
            _tracker.Remove(Context.ConnectionId);
            _logger.LogWarning("Device {DeviceId} presented a wrong device secret on the hub; connection refused", enrolled.Id);
            Context.Abort();
            return;
        }

        // A deactivated user's access token stays valid until it expires; it must not reopen a hub connection.
        if (await _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && !u.IsActive))
        {
            _tracker.Remove(Context.ConnectionId);
            _logger.LogWarning("Deactivated user {UserId} attempted to connect to the hub; connection refused", userId);
            Context.Abort();
            return;
        }

        // Phase 17 (RT-008): a station-bound kitchen screen names its station in the connection URL, so it is in the
        // station group from the first moment and never in the all-stations kitchen group (no window after a reconnect).
        // Phase 12: every group is added through AddToGroupTrackedAsync so HubAccessRefresher can re-evaluate it (SEC-002).
        var stationId = RequestedStation();
        var stationJoined = false;
        if (stationId is { } station)
        {
            try
            {
                await EnsureKitchenBoardAccessAsync();
                await AddToGroupTrackedAsync(HubGroups.Station(station));
                stationJoined = true;
            }
            catch (HubException)
            {
                // No kitchen permission: it falls back to the ordinary role groups, as before.
            }
        }

        // Role groups are for UI routing only; what a user may RECEIVE is decided by the perm: groups (SEC-003). The claims are
        // the current ones (AccessEnforcementMiddleware), and HubAccessRefresher keeps the groups in step afterwards (SEC-002).
        foreach (var role in roles)
        {
            if (stationJoined && string.Equals(role, Roles.Kitchen, StringComparison.Ordinal))
            {
                continue;
            }

            await AddToGroupTrackedAsync(HubGroups.Role(role));
        }

        foreach (var permission in user.FindAll(PosClaimTypes.Permission).Select(c => c.Value).Distinct(StringComparer.Ordinal))
        {
            await AddToGroupTrackedAsync(HubGroups.Permission(permission));
        }

        await AddToGroupTrackedAsync(HubGroups.User(userId));
        if (deviceId is { } online)
        {
            await AddToGroupTrackedAsync(HubGroups.Device(online));
            await DevicePresenceChangedAsync(online, deviceName, isOnline: true, announce: !deviceWasOnline);
        }

        _logger.LogInformation(
            "Hub connected: user {UserId} device {DeviceName} ({ConnectionId}); {Count} connection(s) online",
            userId, deviceName ?? "(none)", Context.ConnectionId, _tracker.Count);

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var info = _tracker.Remove(Context.ConnectionId);
        if (info?.DeviceId is { } deviceId)
        {
            await DevicePresenceChangedAsync(deviceId, info.DeviceName, isOnline: false, announce: !_tracker.IsDeviceOnline(deviceId));
        }

        if (exception is null)
        {
            _logger.LogInformation("Hub disconnected: {ConnectionId}", Context.ConnectionId);
        }
        else
        {
            _logger.LogWarning(exception, "Hub connection lost: {ConnectionId}", Context.ConnectionId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    public DateTime Ping() => DateTime.UtcNow;

    // Phase 17 (RT-006): the counter a client compares the sync marks against.
    public SyncState GetSyncState() => _sequencer?.Current() ?? new SyncState(string.Empty, 0);

    private int? RequestedStation()
    {
        var request = Context.GetHttpContext()?.Request;
        var raw = request?.Headers[HubRoutes.StationHeader].ToString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = request?.Query[HubRoutes.StationQuery].ToString();
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    // Station groups carry that station's kitchen tickets, so only the roles that work with the kitchen board may join
    // them: only users who may view the kitchen board. Anyone else is refused.
    private async Task EnsureKitchenBoardAccessAsync()
    {
        // The same rule as the REST kitchen.view policy (PermissionAuthorization): a role that was granted kitchen.view or
        // kitchen.operate. The permissions are read from the access cache (SEC-002), not from the claims frozen when this
        // long-lived connection opened, so a revoked permission stops station subscriptions at once. No Admin role bypass (SEC-007).
        var userId = int.Parse(Context.User!.FindFirstValue(PosClaimTypes.Subject)!, CultureInfo.InvariantCulture);
        var state = await _access.GetAsync(userId, Context.ConnectionAborted);
        var allowed = !state.Deactivated
            && state.Permissions is { } permissions
            && (permissions.Contains(Permissions.KitchenView) || permissions.Contains(Permissions.KitchenOperate));
        if (!allowed)
        {
            _logger.LogWarning("User {User} without kitchen permission tried to change station subscriptions", userId);
            throw new HubException("You do not have permission to subscribe to kitchen stations.");
        }
    }

    // A kitchen screen bound to a station leaves the all-stations kitchen group, so it receives only its own tickets.
    public async Task JoinStation(int stationId)
    {
        await EnsureKitchenBoardAccessAsync();
        await AddToGroupTrackedAsync(HubGroups.Station(stationId));
        if (Context.User!.IsInRole(Roles.Kitchen))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, HubGroups.Role(Roles.Kitchen));
            _tracker.UntrackGroup(Context.ConnectionId, HubGroups.Role(Roles.Kitchen));
        }
    }

    public async Task LeaveStation(int stationId)
    {
        await EnsureKitchenBoardAccessAsync();
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, HubGroups.Station(stationId));
        _tracker.UntrackGroup(Context.ConnectionId, HubGroups.Station(stationId));
        if (Context.User!.IsInRole(Roles.Kitchen))
        {
            await AddToGroupTrackedAsync(HubGroups.Role(Roles.Kitchen));
        }
    }

    private async Task AddToGroupTrackedAsync(string group)
    {
        // Tracked first: events are sent to the tracker's connection set, so the connection must be listed before it can miss one.
        _tracker.TrackGroup(Context.ConnectionId, group);
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
    }

    // Updates last-seen and, when the device's first connection opens or its last one closes, tells the admin screens.
    // A device can hold several connections (reconnect overlap), so only those two edges are announced.
    private async Task DevicePresenceChangedAsync(Guid deviceId, string? deviceName, bool isOnline, bool announce)
    {
        try
        {
            await _sender.Send(new TouchDeviceCommand(deviceId));
            if (!announce)
            {
                return;
            }

            // Read back so a disconnect caused by deactivation does not announce the device as active again.
            var device = await _db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId);
            await _realtime.PublishAsync(
                HubEvents.DeviceStatusChanged,
                new DeviceStatusChangedEvent
                {
                    DeviceId = deviceId,
                    DeviceName = device?.Name ?? deviceName ?? string.Empty,
                    IsOnline = isOnline,
                    IsActive = device?.IsActive ?? false,
                    TimestampUtc = DateTime.UtcNow,
                },
                RealtimeAudience.ForPermissions(Permissions.DevicesManage));
        }
        catch (Exception ex)
        {
            // Presence bookkeeping must never break the connection.
            _logger.LogWarning(ex, "Could not record presence of device {DeviceId}", deviceId);
        }
    }
}
