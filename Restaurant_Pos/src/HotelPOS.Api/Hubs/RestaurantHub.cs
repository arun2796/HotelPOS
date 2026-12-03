using System.Globalization;
using System.Security.Claims;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Security;
using HotelPOS.Application.Features.Devices.Commands;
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

    public RestaurantHub(
        ConnectionTracker tracker,
        ISender sender,
        IAppDbContext db,
        IRealtimeNotifier realtime,
        ILogger<RestaurantHub> logger,
        RealtimeSequencer? sequencer = null)
    {
        _sequencer = sequencer;
        _tracker = tracker;
        _sender = sender;
        _db = db;
        _realtime = realtime;
        _logger = logger;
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

        if (deviceId is { } device && await _db.Devices.FirstOrDefaultAsync(d => d.Id == device) is { IsActive: false })
        {
            _tracker.Remove(Context.ConnectionId);
            _logger.LogWarning("Deactivated device {DeviceId} attempted to connect to the hub; connection refused", device);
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
        var stationId = RequestedStation();
        var stationJoined = false;
        if (stationId is { } station)
        {
            try
            {
                EnsureKitchenBoardAccess();
                await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Station(station));
                stationJoined = true;
            }
            catch (HubException)
            {
                // No kitchen permission: it falls back to the ordinary role groups, as before.
            }
        }

        foreach (var role in roles)
        {
            if (stationJoined && string.Equals(role, Roles.Kitchen, StringComparison.Ordinal))
            {
                continue;
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Role(role));
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.User(userId));
        if (deviceId is { } online)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Device(online));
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
    private void EnsureKitchenBoardAccess()
    {
        // The same rule as the REST kitchen.view policy (PermissionAuthorization): Admin, or a role that was granted
        // kitchen.view or kitchen.operate. Role names are not used, so editing a role's permissions applies here too.
        var user = Context.User!;
        var allowed = user.IsInRole(Roles.Admin)
            || user.HasClaim(c => c.Type == PosClaimTypes.Permission
                && (c.Value == Permissions.KitchenView || c.Value == Permissions.KitchenOperate));
        if (!allowed)
        {
            _logger.LogWarning("User {User} without kitchen permission tried to change station subscriptions", user.FindFirstValue(PosClaimTypes.Subject));
            throw new HubException("You do not have permission to subscribe to kitchen stations.");
        }
    }

    // A kitchen screen bound to a station leaves the all-stations kitchen group, so it receives only its own tickets.
    public async Task JoinStation(int stationId)
    {
        EnsureKitchenBoardAccess();
        await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Station(stationId));
        if (Context.User!.IsInRole(Roles.Kitchen))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, HubGroups.Role(Roles.Kitchen));
        }
    }

    public async Task LeaveStation(int stationId)
    {
        EnsureKitchenBoardAccess();
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, HubGroups.Station(stationId));
        if (Context.User!.IsInRole(Roles.Kitchen))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, HubGroups.Role(Roles.Kitchen));
        }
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
                RealtimeAudience.ForRoles(Roles.Admin, Roles.Manager));
        }
        catch (Exception ex)
        {
            // Presence bookkeeping must never break the connection.
            _logger.LogWarning(ex, "Could not record presence of device {DeviceId}", deviceId);
        }
    }
}
