using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Devices;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Devices.Queries;

// Final gap closure (SEC-001): read-only view for the owner deciding when to turn Security.DeviceCredentialsEnforced on. It never changes the
// setting. Only active terminals count: a deactivated one is refused anyway. Names only, never a hash or secret.
public sealed record GetDeviceCredentialReadinessQuery : IQuery<DeviceCredentialReadinessDto>, IRequirePermission
{
    public string Permission => Permissions.DevicesManage;
}

internal sealed class GetDeviceCredentialReadinessHandler : IQueryHandler<GetDeviceCredentialReadinessQuery, DeviceCredentialReadinessDto>
{
    private readonly IAppDbContext _db;

    public GetDeviceCredentialReadinessHandler(IAppDbContext db)
    {
        _db = db;
    }

    public async Task<Result<DeviceCredentialReadinessDto>> Handle(GetDeviceCredentialReadinessQuery request, CancellationToken cancellationToken)
    {
        var enforced = await _db.BoolSettingAsync(SettingKeys.DeviceCredentialsEnforced, false, cancellationToken);
        var active = await _db.Devices.AsNoTracking()
            .Where(d => d.IsActive)
            .OrderBy(d => d.Name)
            .Select(d => new { d.Name, Enrolled = d.SecretHash != null && d.SecretHash != string.Empty })
            .ToListAsync(cancellationToken);

        var notEnrolled = active.Where(d => !d.Enrolled).Select(d => d.Name).ToList();
        return new DeviceCredentialReadinessDto
        {
            Enforced = enforced,
            ActiveDevices = active.Count,
            Enrolled = active.Count - notEnrolled.Count,
            NotEnrolled = notEnrolled.Count,
            NotEnrolledDevices = notEnrolled,
            ReadyToEnforce = active.Count > 0 && notEnrolled.Count == 0,
        };
    }
}
