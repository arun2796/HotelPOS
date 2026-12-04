using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Application.Features.Security.Commands;

// Replaces a role's permissions; with ForceRelogin every session of its users must log in again to pick them up.
public sealed record UpdateRolePermissionsCommand(int RoleId, UpdateRolePermissionsRequest Input)
    : ICommand, IHasInput<UpdateRolePermissionsRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.RolesManage;
}

public sealed class UpdateRolePermissionsRequestValidator : AbstractValidator<UpdateRolePermissionsRequest>
{
    public UpdateRolePermissionsRequestValidator()
    {
        RuleFor(x => x.Permissions).NotNull();
        RuleForEach(x => x.Permissions)
            .Must(p => HotelPOS.Contracts.Security.Permissions.All.Contains(p, StringComparer.Ordinal))
            .WithMessage("'{PropertyValue}' is not a known permission.");
    }
}

internal sealed class UpdateRolePermissionsHandler : ICommandHandler<UpdateRolePermissionsCommand>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IClock _clock;
    private readonly ILogger<UpdateRolePermissionsHandler> _logger;
    private readonly IAfterCommit _afterCommit;
    private readonly HotelPOS.Application.Security.IAccessChangeNotifier _access;

    public UpdateRolePermissionsHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IClock clock,
        ILogger<UpdateRolePermissionsHandler> logger,
        IAfterCommit afterCommit,
        HotelPOS.Application.Security.IAccessChangeNotifier access)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
        _logger = logger;
        _afterCommit = afterCommit;
        _access = access;
    }

    public async Task<Result> Handle(UpdateRolePermissionsCommand command, CancellationToken cancellationToken)
    {
        var (roleId, request) = (command.RoleId, command.Input);
        var role = await _db.Roles
            .Include(r => r.Permissions)
            .FirstOrDefaultAsync(r => r.Id == roleId, cancellationToken);

        if (role is null)
        {
            return AppErrors.NotFound("Role", roleId);
        }

        if (string.Equals(role.Name, Roles.Admin, StringComparison.OrdinalIgnoreCase))
        {
            return AppErrors.BusinessRule("Administrator role permissions are protected and cannot be modified.");
        }

        var validPermissions = request.Permissions
            .Where(p => Permissions.All.Contains(p, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // A built-in role keeps the minimum it needs to do its job; custom roles are free.
        var missingCore = role.IsSystem
            ? RolePermissionMap.CoreFor(role.Name).Except(validPermissions, StringComparer.Ordinal).ToList()
            : new List<string>();
        if (missingCore.Count > 0)
        {
            return AppErrors.Validation(nameof(request.Permissions),
                $"The {role.Name} role must keep its core permissions: {string.Join(", ", missingCore)}.");
        }

        var oldPerms =role.Permissions.Select(p => p.Permission).OrderBy(p => p).ToList();

        var currentRolePermissions = await _db.RolePermissions
            .Where(rp => rp.RoleId == roleId)
            .ToListAsync(cancellationToken);
        _db.RolePermissions.RemoveRange(currentRolePermissions);

        foreach (var perm in validPermissions)
        {
            _db.RolePermissions.Add(new RolePermission(role.Id, perm));
        }

        _audit.Add(
            AuditActions.RolePermissionsUpdated,
            nameof(Role),
            role.Id.ToString(),
            oldValues: new { Permissions = oldPerms },
            newValues: new { Permissions = validPermissions, request.ForceRelogin });

        if (request.ForceRelogin)
        {
            var userIds = await _db.UserRoles
                .Where(ur => ur.RoleId == roleId)
                .Select(ur => ur.UserId)
                .ToListAsync(cancellationToken);

            var activeTokens = await _db.RefreshTokens
                .Where(t => userIds.Contains(t.UserId) && t.RevokedAt == null)
                .ToListAsync(cancellationToken);

            var now = _clock.UtcNow;
            foreach (var token in activeTokens)
            {
                token.Revoke(now, "Role permissions updated (force re-login)");
            }

            _logger.LogInformation("Forced re-login for role {RoleName}: revoked {TokenCount} active sessions across {UserCount} users",
                role.Name, activeTokens.Count, userIds.Count);
        }

        await _db.SaveChangesAsync(cancellationToken);

        // SEC-002: the role's users get the new permissions on their next request (cache dropped) and their open hub connections
        // move into/out of the groups the new permissions allow, without waiting for the access token to expire.
        var affected = await _db.UserRoles.Where(ur => ur.RoleId == roleId).Select(ur => ur.UserId).ToListAsync(cancellationToken);
        _afterCommit.Enqueue(() => _access.UsersChangedAsync(affected));
        return Result.Success();
    }
}
