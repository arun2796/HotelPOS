using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Tests.Support;

public sealed class TestClock : IClock
{
    public static readonly DateTime Start = new(2026, 10, 7, 6, 30, 0, DateTimeKind.Utc);

    public DateTime UtcNow { get; set; } = Start;

    public void Reset() => UtcNow = Start;

    public void Advance(TimeSpan by) => UtcNow = UtcNow.Add(by);
}

public sealed class TestCurrentUser : ICurrentUser
{
    // Requests sent concurrently from one test can come from different terminals (each async flow sets its own).
    private static readonly AsyncLocal<Guid?> DeviceOfFlow = new();

    // Likewise the signed-in user: a waiter and a cashier may act at the same moment (Phase 6 concurrency matrix).
    private static readonly AsyncLocal<FlowUser?> UserOfFlow = new();

    private sealed record FlowUser(int UserId, string UserName, IReadOnlyList<string> Roles, IReadOnlyList<string> Permissions);

    private int? _userId;
    private string? _userName;
    private IReadOnlyList<string> _roles = Array.Empty<string>();
    private IReadOnlyList<string> _permissions = Array.Empty<string>();

    private Guid? _deviceId;

    public bool IsAuthenticated => UserId is not null;
    public int? UserId
    {
        get => UserOfFlow.Value?.UserId ?? _userId;
        set => _userId = value;
    }

    public string? UserName
    {
        get => UserOfFlow.Value?.UserName ?? _userName;
        set => _userName = value;
    }

    public IReadOnlyList<string> Roles
    {
        get => UserOfFlow.Value?.Roles ?? _roles;
        set => _roles = value;
    }

    public static void UseUserInThisFlow(int userId, string userName, params string[] roles) =>
        UserOfFlow.Value = new FlowUser(userId, userName, roles, RolePermissionMap.For(roles));

    public Guid? DeviceId
    {
        get => DeviceOfFlow.Value ?? _deviceId;
        set => _deviceId = value;
    }

    public static void UseDeviceInThisFlow(Guid deviceId) => DeviceOfFlow.Value = deviceId;
    public string? DeviceName { get; set; }
    public string? MachineName { get; set; } = "TEST-PC";
    public string? IpAddress { get; set; } = "127.0.0.1";
    public string? CorrelationId { get; set; } = "test-correlation";

    // Defaults of the signed-in roles, as a fresh token would carry; tests may narrow it.
    public IReadOnlyList<string> Permissions
    {
        get => UserOfFlow.Value?.Permissions ?? _permissions;
        set => _permissions = value;
    }

    public bool IsInRole(string role) => Roles.Contains(role);

    // Phase 12 (SEC-003): no Admin bypass any more - the double answers from the permission list, like the real user does
    // (Admin gets the seeded map, which leaves out the kitchen floor permissions).
    public bool HasPermission(string permission) =>
        string.Equals(permission, Contracts.Security.Permissions.KitchenOperate, StringComparison.Ordinal)
            ? Permissions.Contains(permission)
            : string.Equals(permission, Contracts.Security.Permissions.KitchenView, StringComparison.Ordinal)
                ? Permissions.Contains(permission) || Permissions.Contains(Contracts.Security.Permissions.KitchenOperate)
                : Permissions.Contains(permission);

    public void SignIn(int userId, string userName, params string[] roles)
    {
        UserId = userId;
        UserName = userName;
        Roles = roles;
        Permissions = RolePermissionMap.For(roles);
    }

    public void Reset()
    {
        UserId = null;
        UserName = null;
        Roles = Array.Empty<string>();
        Permissions = Array.Empty<string>();
        DeviceId = null;
        DeviceName = null;
    }
}

public sealed class RecordingRealtimeNotifier : IRealtimeNotifier
{
    private readonly List<(string EventName, object Payload, RealtimeAudience Audience)> _events = new();

    public IReadOnlyList<(string EventName, object Payload, RealtimeAudience Audience)> Events
    {
        get
        {
            lock (_events)
            {
                return _events.ToList();
            }
        }
    }

    public Task PublishAsync(string eventName, object payload, RealtimeAudience audience, CancellationToken cancellationToken = default)
    {
        lock (_events)
        {
            _events.Add((eventName, payload, audience));
        }

        return Task.CompletedTask;
    }

    public void Reset()
    {
        lock (_events)
        {
            _events.Clear();
        }
    }
}

public sealed class RecordingConnectionTracker : IOnlineDeviceTracker
{
    public List<int> DisconnectedUsers { get; } = new();

    public IReadOnlySet<Guid> OnlineDeviceIds() => new HashSet<Guid>();

    public bool IsDeviceOnline(Guid deviceId) => false;

    public Task<int> DisconnectDeviceAsync(Guid deviceId, CancellationToken cancellationToken = default) => Task.FromResult(0);

    public Task<int> DisconnectUserAsync(int userId, CancellationToken cancellationToken = default)
    {
        DisconnectedUsers.Add(userId);
        return Task.FromResult(1);
    }

    public void Reset() => DisconnectedUsers.Clear();
}

public sealed class FakePresenceTracker : IPresenceTracker
{
    public List<PresenceEntry> Entries { get; } = new();

    public IReadOnlyList<PresenceEntry> Snapshot() => Entries.ToList();

    public void Reset() => Entries.Clear();
}
