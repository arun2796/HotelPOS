using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Security;

// The permissions a set of roles holds, as stored in RolePermissions (editable by the admin).
internal sealed class RolePermissions
{
    private readonly IAppDbContext _db;

    public RolePermissions(IAppDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<string>> ForRolesAsync(IEnumerable<string> roles, CancellationToken cancellationToken)
    {
        var roleList = roles.ToList();
        var notForAdmin = Permissions.NotForAdmin.ToArray();

        // SEC-007: Admin is no longer special-cased here or in the authorization handler. Its permissions are rows like any other
        // role's, kept complete by the seeder on every start. The only rule kept is HPOS-F002: kitchen workflow mutations are never
        // Admin's own, so a stale Admin row for one of them is ignored (the seeder deletes it); another role of the same user
        // can still grant it.
        var rows = await _db.RolePermissions
            .Where(rp => roleList.Contains(rp.Role!.Name))
            .Select(rp => new { Role = rp.Role!.Name, rp.Permission })
            .ToListAsync(cancellationToken);

        // No fallback to the default map: a role an admin emptied must stay empty.
        return rows
            .Where(r => !(string.Equals(r.Role, Roles.Admin, StringComparison.OrdinalIgnoreCase) && notForAdmin.Contains(r.Permission)))
            .Select(r => r.Permission)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }
}
