namespace HotelPOS.Application.Common.Interfaces;

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    int? UserId { get; }
    string? UserName { get; }
    IReadOnlyList<string> Roles { get; }
    Guid? DeviceId { get; }
    string? DeviceName { get; }
    string? MachineName { get; }
    string? IpAddress { get; }
    string? CorrelationId { get; }

    bool IsInRole(string role);

    // Permissions come from the current RolePermissions rows (cached 30 s); Admin has no bypass (SEC-007).
    bool HasPermission(string permission);
}
