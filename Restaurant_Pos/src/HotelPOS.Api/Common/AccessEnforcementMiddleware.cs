using System.Globalization;
using System.Security.Claims;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Security;
using HotelPOS.Application.Security;
using HotelPOS.Application.Common;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Api.Common;

// A token stays valid until it expires (up to an hour), so a deactivated device or user is refused on every request
// here, not only at the next sign-in or token renewal. The same check enforces "must change password": a password
// set by an administrator (first admin, reset) opens nothing but the auth endpoints until the user replaces it.
// All answers are cached and dropped by the admin actions and the password commands.
//
// Phase 12 (SEC-002): the role and permission claims of the token are REPLACED by the user's current ones (cached 30 s, dropped
// when a role or a user's roles change), so revoking a permission applies on the next request instead of when the token expires.
// This middleware therefore runs before UseAuthorization.
public sealed class AccessEnforcementMiddleware
{
    private readonly RequestDelegate _next;

    public AccessEnforcementMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IAppDbContext db, IDeviceAccessCache devices, IUserAccessResolver users)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            if (Guid.TryParse(context.User.FindFirst(PosClaimTypes.DeviceId)?.Value, out var deviceId)
                && await IsDeviceDeactivatedAsync(db, devices, deviceId, context.RequestAborted))
            {
                await ApiResponseWriter.WriteErrorAsync(
                    context, StatusCodes.Status403Forbidden, ErrorCodes.DeviceDisabled, "Device is disabled. Contact your administrator.");
                return;
            }

            if (int.TryParse(context.User.FindFirst(PosClaimTypes.Subject)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId))
            {
                var state = await users.GetAsync(userId, context.RequestAborted);
                if (state.Deactivated)
                {
                    await ApiResponseWriter.WriteErrorAsync(
                        context, StatusCodes.Status403Forbidden, ErrorCodes.AccountDisabled, "This account is disabled. Contact your manager.");
                    return;
                }

                if (state.MustChangePassword && RequiresCurrentPassword(context.Request.Path))
                {
                    await ApiResponseWriter.WriteErrorAsync(
                        context, StatusCodes.Status403Forbidden, ErrorCodes.PasswordChangeRequired,
                        "Change your password before continuing. The one you signed in with was set by an administrator.");
                    return;
                }

                ApplyCurrentAccess(context.User, state);
            }

            // SEC-001(a): once the owner turns enforcement on, a token without a terminal (issued in transition mode, or a script) is refused.
            if (!context.User.HasClaim(c => c.Type == PosClaimTypes.DeviceId)
                && RequiresDeviceClaim(context.Request.Path)
                && await db.BoolSettingAsync(SettingKeys.DeviceCredentialsEnforced, false, context.RequestAborted)
                && !IsLoopbackDeviceAdmin(context))
            {
                await ApiResponseWriter.WriteErrorAsync(
                    context, StatusCodes.Status401Unauthorized, ErrorCodes.DeviceNotEnrolled,
                    "This terminal is not registered. Sign in again from a registered terminal.");
                return;
            }
        }

        await _next(context);
    }

    // Swaps the token's role and permission claims for the current ones. Only when something differs, so the common request
    // does not touch the identity.
    internal static void ApplyCurrentAccess(ClaimsPrincipal principal, UserAccessState state)
    {
        if (state.Permissions is null || state.Roles is null || principal.Identity is not ClaimsIdentity identity)
        {
            return;
        }

        Replace(identity, PosClaimTypes.Permission, state.Permissions);
        Replace(identity, PosClaimTypes.Role, state.Roles);
    }

    private static void Replace(ClaimsIdentity identity, string claimType, IReadOnlyList<string> values)
    {
        var current = identity.FindAll(claimType).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
        if (current.SetEquals(values))
        {
            return;
        }

        foreach (var claim in identity.FindAll(claimType).ToList())
        {
            identity.RemoveClaim(claim);
        }

        foreach (var value in values)
        {
            identity.AddClaim(new Claim(claimType, value));
        }
    }

    // Only the API proper: signing in, renewing, signing out, reading one's own profile and changing the password
    // stay open (/api/auth/**), as do the version/update check, the hub and the static files.
    public static bool RequiresCurrentPassword(PathString path) =>
        path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWithSegments("/api/auth", StringComparison.OrdinalIgnoreCase)
        && !path.StartsWithSegments("/api/system/info", StringComparison.OrdinalIgnoreCase);

    // The API proper and the hub; sign-in, renewal and the version check stay open (same exemptions as the password rule).
    public static bool RequiresDeviceClaim(PathString path) =>
        RequiresCurrentPassword(path) || path.StartsWithSegments("/hubs", StringComparison.OrdinalIgnoreCase);

    // The only deviceless token an enforced server accepts: a devices.manage holder on the server machine itself (mirrors DeviceLoginGate).
    private static bool IsLoopbackDeviceAdmin(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address
        && System.Net.IPAddress.IsLoopback(address)
        && context.User.HasClaim(PosClaimTypes.Permission, Permissions.DevicesManage);

    private static async Task<bool> IsDeviceDeactivatedAsync(IAppDbContext db, IDeviceAccessCache cache, Guid deviceId, CancellationToken cancellationToken)
    {
        if (cache.IsDeactivated(deviceId) is { } known)
        {
            return known;
        }

        var deactivated = await db.Devices.AsNoTracking().AnyAsync(d => d.Id == deviceId && !d.IsActive, cancellationToken);
        cache.Remember(deviceId, deactivated);
        return deactivated;
    }
}
