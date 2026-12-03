using System.Collections.Concurrent;

namespace HotelPOS.Application.Security;

// What AccessEnforcementMiddleware needs to know about a signed-in user on every request. Phase 12 (SEC-002): it also carries the
// user's CURRENT roles and permissions, so a role or permission change applies within the cache lifetime instead of when the access
// token expires. Roles/Permissions are null only for an entry written by an older caller; the resolver treats such an entry as a miss.
public readonly record struct UserAccessState(
    bool Deactivated,
    bool MustChangePassword,
    IReadOnlyList<string>? Roles = null,
    IReadOnlyList<string>? Permissions = null);

public interface IUserAccessCache
{
    UserAccessState? Get(int userId);

    void Remember(int userId, UserAccessState state);

    // Drop the entry so the next request reads the database again (after a password change or reset, a (de)activation).
    void Forget(int userId);

    // Drop every entry (a role's permissions changed: all its users must be re-read).
    void ForgetAll();
}

// The user counterpart of DeviceAccessCache: an access token stays valid for up to an hour, so without a
// per-request check a deactivated user could keep working until it expires, and a user who must change the
// password could keep using the old one. Filled from the database on a miss; the commands that change the state
// forget the entry after their commit. Entries also expire after Ttl (30 s, SEC-002) so a change made through a path that
// forgot to bust the cache (another server process, a direct database edit) is still picked up quickly.
public sealed class UserAccessCache : IUserAccessCache
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<int, (UserAccessState State, long ExpiresAtTick)> _states = new();

    public UserAccessState? Get(int userId)
    {
        if (!_states.TryGetValue(userId, out var entry))
        {
            return null;
        }

        if (Environment.TickCount64 >= entry.ExpiresAtTick)
        {
            _states.TryRemove(userId, out _);
            return null;
        }

        return entry.State;
    }

    public void Remember(int userId, UserAccessState state) =>
        _states[userId] = (state, Environment.TickCount64 + (long)Ttl.TotalMilliseconds);

    public void Forget(int userId) => _states.TryRemove(userId, out _);

    public void ForgetAll() => _states.Clear();
}
