using System.Net;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Licensing;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Devices;

// Phase 12 (SEC-001): decides which terminal a sign-in comes from. Before, the terminal was a client-asserted, optional NAME: leaving
// it out skipped the device and licence checks, and a new name created a new, active device. Now:
//   * a terminal that was issued a device secret must present it (with its id); the name no longer identifies it, so renaming the client
//     cannot shed a deactivation, and the licence count follows the registered device rows;
//   * a terminal with no secret yet (a row from before Phase 12, a freshly seen name, or one an administrator reset) is enrolled by the
//     server when its client asks (LoginRequest.EnrolDevice: it can store the secret) and gets the secret in the response (shown once). A client
//     that does not ask is not enrolled while enforcement is off, so pre-Phase-12 clients keep working through the transition;
//   * Security.DeviceCredentialsEnforced = true tightens the transition: no sign-in without a terminal (loopback administrator excepted)
//     and enrolment only while an administrator (devices.manage) signs in on the terminal.
internal sealed class DeviceLoginGate
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly DeviceRegistry _devices;
    private readonly ILicenseService _licenses;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public DeviceLoginGate(IAppDbContext db, IAuditTrail audit, DeviceRegistry devices, ILicenseService licenses, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _audit = audit;
        _devices = devices;
        _licenses = licenses;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<Result<DeviceLogin>> ResolveAsync(LoginRequest request, User user, IReadOnlyList<string> permissions, CancellationToken cancellationToken)
    {
        var enforced = await _db.BoolSettingAsync(SettingKeys.DeviceCredentialsEnforced, false, cancellationToken);
        // Enrolment (issuing the secret) happens only when the client asks for it (it can store the secret) and, in enforced mode, only for an administrator.
        var enrolRequested = request.EnrolDevice;
        var hasName = !string.IsNullOrWhiteSpace(request.DeviceName);

        Device? device = null;
        if (request.DeviceId is { } claimedId)
        {
            device = await _db.Devices.FirstOrDefaultAsync(d => d.Id == claimedId, cancellationToken);
        }

        if (device is null && hasName)
        {
            var normalized = Device.Normalize(request.DeviceName!);
            var byName = await _db.Devices.FirstOrDefaultAsync(d => d.Name == normalized, cancellationToken);

            // The name alone is not a credential: an enrolled terminal is found by id + secret only.
            if (byName is { HasSecret: true })
            {
                return Refuse(user, request, "SecretRequired", AppErrors.DeviceSecretInvalid());
            }

            device = byName;
        }

        if (device is null && !hasName)
        {
            // No terminal at all. Allowed in transition (scripts, load tests, old clients); in enforced mode only for an administrator
            // on the server machine itself.
            if (!enforced || (permissions.Contains(Permissions.DevicesManage) && IsLoopback(_currentUser.IpAddress)))
            {
                return new DeviceLogin(null, null);
            }

            return Refuse(user, request, "NoDevice", AppErrors.DeviceNotEnrolled());
        }

        if (device is { HasSecret: true } && !DeviceCredentials.Matches(device, request.DeviceSecret))
        {
            return Refuse(user, request, "WrongSecret", AppErrors.DeviceSecretInvalid());
        }

        if (device is { IsActive: false })
        {
            return AppErrors.DeviceDisabled(device.Name);
        }

        // Not enrolled yet (new name, legacy row, admin reset).
        var enrolling = device is null || !device.HasSecret;
        if (enrolling && enforced && !(enrolRequested && permissions.Contains(Permissions.DevicesManage)))
        {
            return Refuse(user, request, "NotEnrolled", AppErrors.DeviceNotEnrolled());
        }

        var name = device?.Name ?? request.DeviceName!;
        if (await _licenses.CheckTerminalAsync(name, cancellationToken) is { } limit)
        {
            return limit;
        }

        device = await _devices.UpsertAsync(
            device?.Name ?? request.DeviceName!,
            request.DeviceType ?? device?.Type ?? DeviceType.Waiter,
            request.MachineName,
            request.AppVersion,
            stationId: null,
            cancellationToken);

        if (!device.IsActive)
        {
            return AppErrors.DeviceDisabled(device.Name);
        }

        string? secret = null;
        if (!device.HasSecret && enrolRequested)
        {
            secret = await DeviceCredentials.TryEnrolAsync(_db, device, _clock.UtcNow, cancellationToken);
            if (secret is null)
            {
                // Another sign-in enrolled this terminal a moment ago: it holds the secret, this one does not.
                return Refuse(user, request, "EnrolRace", AppErrors.DeviceSecretInvalid());
            }

            _audit.Add(AuditActions.DeviceEnrolled, nameof(Device), device.Id.ToString(),
                newValues: new { device.Name, EnrolledBy = user.Username, Enforced = enforced },
                actor: new AuditActor(user.Id, user.Username));
        }

        return new DeviceLogin(device, secret);
    }

    private AppError Refuse(User user, LoginRequest request, string reason, AppError error)
    {
        _audit.Add(AuditActions.LoginFailed, nameof(User), user.Id.ToString(),
            newValues: new { Reason = "Device" + reason, request.DeviceName, request.DeviceId },
            actor: new AuditActor(user.Id, user.Username));
        return error;
    }

    private static bool IsLoopback(string? ip) => IPAddress.TryParse(ip, out var address) && IPAddress.IsLoopback(address);
}

internal sealed record DeviceLogin(Device? Device, string? IssuedSecret);
