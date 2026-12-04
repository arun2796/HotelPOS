namespace HotelPOS.Application.Common.Interfaces;

public sealed record RealtimeAudience
{
    public bool Everyone { get; init; }

    // Role names: for UI routing only (SEC-003). Authorisation-relevant audiences use Permissions.
    public IReadOnlyList<string> Roles { get; init; } = Array.Empty<string>();

    // Phase 12 (SEC-003): everyone who currently holds ANY of these permissions. Hub connections are kept in sync with their
    // user's permissions (SEC-002), so a custom role receives what its permissions allow and a revoked permission stops the stream.
    public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();
    public IReadOnlyList<int> UserIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> StationIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<Guid> DeviceIds { get; init; } = Array.Empty<Guid>();

    public static RealtimeAudience All { get; } = new() { Everyone = true };

    public static RealtimeAudience ForRoles(params string[] roles) => new() { Roles = roles };

    public static RealtimeAudience ForPermissions(params string[] permissions) => new() { Permissions = permissions };
}

public interface IRealtimeNotifier
{
    Task PublishAsync(string eventName, object payload, RealtimeAudience audience, CancellationToken cancellationToken = default);
}
