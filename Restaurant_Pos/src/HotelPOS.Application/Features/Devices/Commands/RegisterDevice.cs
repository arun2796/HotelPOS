using HotelPOS.Application.Features.Licensing;
using FluentValidation;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Common;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Devices;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Devices.Commands;

// A signed-in terminal registers (or re-registers) itself; open to every signed-in role.
public sealed record RegisterDeviceCommand(RegisterDeviceRequest Input)
    : ICommand<DeviceDto>, IHasInput<RegisterDeviceRequest>, IAuditedCommand;

public sealed class RegisterDeviceRequestValidator : AbstractValidator<RegisterDeviceRequest>
{
    public RegisterDeviceRequestValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty()
            .Length(DeviceNameRules.MinLength, DeviceNameRules.MaxLength)
            .Matches(DeviceNameRules.Pattern).WithMessage("Device name may contain letters, digits, '-' and '_' only.");
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.MachineName).MaximumLength(100);
        RuleFor(x => x.AppVersion).MaximumLength(30);
        RuleFor(x => x.StationId).GreaterThan(0).When(x => x.StationId is not null);
    }
}

internal sealed class RegisterDeviceHandler : ICommandHandler<RegisterDeviceCommand, DeviceDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly DeviceRegistry _devices;
    private readonly ILicenseService _licenses;
    private readonly ICurrentUser _currentUser;

    public RegisterDeviceHandler(IAppDbContext db, IClock clock, DeviceRegistry devices, ILicenseService licenses, ICurrentUser currentUser)
    {
        _db = db;
        _clock = clock;
        _devices = devices;
        _licenses = licenses;
        _currentUser = currentUser;
    }

    public async Task<Result<DeviceDto>> Handle(RegisterDeviceCommand command, CancellationToken cancellationToken)
    {
        var request = command.Input;
        if (request.StationId is { } stationId
            && !await _db.PreparationStations.AnyAsync(s => s.Id == stationId && s.IsActive, cancellationToken))
        {
            return AppErrors.Validation("stationId", $"Preparation station {stationId} does not exist or is inactive.");
        }

        // Phase 12 (SEC-001): registering is not a way round the device secret. A terminal that already has one may only re-register
        // itself (its token carries its id); a terminal without one is enrolled here, and when device credentials are enforced only
        // an administrator may do that.
        var normalized = Device.Normalize(request.Name);
        var existing = await _db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Name == normalized, cancellationToken);
        if (existing is { HasSecret: true } && _currentUser.DeviceId != existing.Id)
        {
            return AppErrors.DeviceSecretInvalid();
        }

        var enrolling = existing is null || !existing.HasSecret;
        if (enrolling && request.EnrolDevice
            && await _db.BoolSettingAsync(SettingKeys.DeviceCredentialsEnforced, false, cancellationToken)
            && !_currentUser.HasPermission(Permissions.DevicesManage))
        {
            return AppErrors.DeviceNotEnrolled();
        }

        if (await _licenses.CheckTerminalAsync(request.Name, cancellationToken) is { } limit)
        {
            return limit;
        }

        var device = await _devices.UpsertAsync(request.Name, request.Type, request.MachineName, request.AppVersion, request.StationId, cancellationToken);
        if (!device.IsActive)
        {
            return AppErrors.DeviceDisabled(device.Name);
        }

        string? secret = null;
        if (!device.HasSecret && request.EnrolDevice)
        {
            secret = await DeviceCredentials.TryEnrolAsync(_db, device, _clock.UtcNow, cancellationToken);
            if (secret is null)
            {
                return AppErrors.DeviceSecretInvalid();
            }
        }

        device.Touch(_clock.UtcNow);
        await _db.SaveChangesAsync(cancellationToken);
        return DeviceRegistry.ToRegistrationDto(device) with { DeviceSecret = secret };
    }
}
