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
        if (roleList.Contains(Roles.Admin, StringComparer.OrdinalIgnoreCase))
        {
            // HPOS-F002: Admin monitoring mode does NOT implicitly grant kitchen workflow mutations unless
            // the user also carries another role (e.g. Kitchen or Manager) that explicitly holds KitchenOperate.
            var notForAdmin = Permissions.NotForAdmin.ToArray();
            var extraKitchenOperate = roleList.Any(r => !string.Equals(r, Roles.Admin, StringComparison.OrdinalIgnoreCase))
                && await _db.RolePermissions.AnyAsync(
                    rp => roleList.Contains(rp.Role!.Name)
                        && rp.Role!.Name != Roles.Admin
                        && notForAdmin.Contains(rp.Permission),
                    cancellationToken);

            return extraKitchenOperate
                ? Permissions.All
                : Permissions.All.Where(p => !Permissions.NotForAdmin.Contains(p)).ToList();
        }

        // No fallback to the default map: a role an admin emptied must stay empty.
        return await _db.RolePermissions
            .Where(rp => roleList.Contains(rp.Role!.Name))
            .Select(rp => rp.Permission)
            .Distinct()
            .OrderBy(p => p)
            .ToListAsync(cancellationToken);
    }
}
