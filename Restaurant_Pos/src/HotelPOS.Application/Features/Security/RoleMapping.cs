using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Identity;

namespace HotelPOS.Application.Features.Security;

internal static class RoleMapping
{
    // SEC-007: every role, Admin included, shows the rows it actually has (the seeder keeps Admin's complete).
    public static RolePermissionsDto ToPermissionsDto(Role role)
    {
        var permissions = role.Permissions
            .Select(p => p.Permission)
            .Where(p => !(string.Equals(role.Name, Roles.Admin, StringComparison.OrdinalIgnoreCase) && Permissions.NotForAdmin.Contains(p)))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        return new RolePermissionsDto
        {
            RoleId = role.Id,
            RoleName = role.Name,
            Description = role.Description,
            IsSystem = role.IsSystem,
            Permissions = permissions,
            CorePermissions = role.IsSystem ? RolePermissionMap.CoreFor(role.Name) : Array.Empty<string>(),
        };
    }
}
