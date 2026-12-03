using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Devices.Commands;

// Phase 12 (SEC-001): the administrator clears a terminal's device secret (a lost or re-imaged PC, a terminal that must re-enrol). Its
// sessions are revoked and its hub connections closed; at its next sign-in the server enrols it again and issues a new secret.
// While device credentials are enforced, that re-enrolment needs an administrator to sign in on the terminal.
public sealed record ResetDeviceSecretCommand(Guid Id) : ICommand, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.DevicesManage;
}

internal sealed class ResetDeviceSecretHandler : ICommandHandler<ResetDeviceSecretCommand>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IOnlineDeviceTracker _onlineTracker;
    private readonly IClock _clock;

    public ResetDeviceSecretHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, IOnlineDeviceTracker onlineTracker, IClock clock)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _onlineTracker = onlineTracker;
        _clock = clock;
    }

    public async Task<Result> Handle(ResetDeviceSecretCommand command, CancellationToken cancellationToken)
    {
        var id = command.Id;
        var device = await _db.Devices.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (device is null)
        {
            return AppErrors.NotFound("Device", id);
        }

        device.ClearSecret();

        var now = _clock.UtcNow;
        var tokens = await _db.RefreshTokens.Where(t => t.DeviceId == id && t.RevokedAt == null).ToListAsync(cancellationToken);
        foreach (var token in tokens)
        {
            token.Revoke(now, "Device secret reset");
        }

        _audit.Add(AuditActions.DeviceSecretReset, nameof(Device), device.Id.ToString(),
            newValues: new { device.Name, RevokedSessions = tokens.Count });
        await _db.SaveChangesAsync(cancellationToken);

        _afterCommit.Enqueue(async () => await _onlineTracker.DisconnectDeviceAsync(id, CancellationToken.None));
        return Result.Success();
    }
}
