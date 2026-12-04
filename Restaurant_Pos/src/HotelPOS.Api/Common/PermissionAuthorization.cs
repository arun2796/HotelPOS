using HotelPOS.Application.Common.Security;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;

namespace HotelPOS.Api.Common;

public sealed class PermissionRequirement : IAuthorizationRequirement
{
    public string Permission { get; }

    public PermissionRequirement(string permission)
    {
        Permission = permission;
    }
}

// Phase 12 (SEC-003): satisfied by ANY of the listed permissions. Used where a route was open to two unrelated role groups
// (for example the kitchen ticket read: kitchen staff and waiters).
public sealed class AnyPermissionRequirement : IAuthorizationRequirement
{
    public IReadOnlyList<string> Permissions { get; }

    public AnyPermissionRequirement(params string[] permissions)
    {
        Permissions = permissions;
    }
}

public static class PermissionPolicies
{
    // Policy names for the "any of" rules (registered in ApiServiceRegistration).
    public const string KitchenTicketRead = "any:kitchen.view|kitchen.pickup";

    public static IEnumerable<(string Name, string[] Permissions)> AnyOf { get; } = new[]
    {
        (KitchenTicketRead, new[] { Contracts.Security.Permissions.KitchenView, Contracts.Security.Permissions.KitchenPickup }),
    };
}

// SEC-007: no role bypass. Whatever the user holds is a permission claim, and the claims are refreshed per request from the
// access cache (AccessEnforcementMiddleware, SEC-002), so a role edit applies within seconds. Admin holds its permissions as seeded
// rows (never kitchen.operate/handover/recall/pickup, HPOS-F002).
public sealed class PermissionAuthorizationHandler : IAuthorizationHandler
{
    public Task HandleAsync(AuthorizationHandlerContext context)
    {
        foreach (var requirement in context.PendingRequirements.ToList())
        {
            switch (requirement)
            {
                case PermissionRequirement single when Has(context, single.Permission):
                case AnyPermissionRequirement any when any.Permissions.Any(p => Has(context, p)):
                    context.Succeed(requirement);
                    break;
            }
        }

        return Task.CompletedTask;
    }

    private static bool Has(AuthorizationHandlerContext context, string permission)
    {
        if (context.User.HasClaim(c => c.Type == PosClaimTypes.Permission && string.Equals(c.Value, permission, StringComparison.Ordinal)))
        {
            return true;
        }

        // The same rule as before Phase 12: kitchen.operate also lets a user look at the board.
        return string.Equals(permission, Permissions.KitchenView, StringComparison.Ordinal)
            && context.User.HasClaim(c => c.Type == PosClaimTypes.Permission && string.Equals(c.Value, Permissions.KitchenOperate, StringComparison.Ordinal));
    }
}
