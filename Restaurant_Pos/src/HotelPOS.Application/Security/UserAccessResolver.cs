using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Features.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Security;

// The user's current access (active flag, roles, permissions) from the cache, or from the database on a miss.
public interface IUserAccessResolver
{
    Task<UserAccessState> GetAsync(int userId, CancellationToken cancellationToken);
}

internal sealed class UserAccessResolver : IUserAccessResolver
{
    private readonly IAppDbContext _db;
    private readonly IUserAccessCache _cache;
    private readonly RolePermissions _permissions;

    public UserAccessResolver(IAppDbContext db, IUserAccessCache cache, RolePermissions permissions)
    {
        _db = db;
        _cache = cache;
        _permissions = permissions;
    }

    public async Task<UserAccessState> GetAsync(int userId, CancellationToken cancellationToken)
    {
        if (_cache.Get(userId) is { Permissions: not null } known)
        {
            return known;
        }

        var user = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.MustChangePassword, Roles = u.UserRoles.Select(ur => ur.Role!.Name).ToList() })
            .FirstOrDefaultAsync(cancellationToken);

        // A token for a user who no longer exists is treated as deactivated (and holds nothing).
        var state = user is null
            ? new UserAccessState(Deactivated: true, MustChangePassword: false, Array.Empty<string>(), Array.Empty<string>())
            : new UserAccessState(
                Deactivated: !user.IsActive,
                MustChangePassword: user.MustChangePassword,
                user.Roles.OrderBy(r => r, StringComparer.Ordinal).ToList(),
                user.IsActive ? await _permissions.ForRolesAsync(user.Roles, cancellationToken) : Array.Empty<string>());
        _cache.Remember(userId, state);
        return state;
    }
}

// Tells the live connections that a user's roles or permissions changed: drops the cached access and moves each open hub
// connection into/out of the groups the new permissions allow (SEC-002). The default does nothing but forget; the API host replaces it.
public interface IAccessChangeNotifier
{
    Task UsersChangedAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default);
}

internal sealed class CacheOnlyAccessChangeNotifier : IAccessChangeNotifier
{
    private readonly IUserAccessCache _cache;

    public CacheOnlyAccessChangeNotifier(IUserAccessCache cache)
    {
        _cache = cache;
    }

    public Task UsersChangedAsync(IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default)
    {
        foreach (var id in userIds)
        {
            _cache.Forget(id);
        }

        return Task.CompletedTask;
    }
}
