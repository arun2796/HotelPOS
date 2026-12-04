using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Devices;

public sealed record RegisterDeviceRequest
{
    public string Name { get; init; } = string.Empty;
    public DeviceType Type { get; init; }
    public string? MachineName { get; init; }
    public string? AppVersion { get; init; }
    public int? StationId { get; init; }

    // Phase 12 (SEC-001): ask the server to enrol this terminal and return its device secret (shown once). Without it a terminal that has no secret stays unenrolled.
    public bool EnrolDevice { get; init; }
}

public sealed record DeviceDto
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public DeviceType Type { get; init; }
    public string? MachineName { get; init; }
    public string? AppVersion { get; init; }
    public int? StationId { get; init; }
    public string? StationName { get; init; }
    public bool IsActive { get; init; }
    public bool IsOnline { get; init; }
    public DateTime? LastSeenAtUtc { get; init; }
    public DateTime RegisteredAtUtc { get; init; }
    public DateTime? DeactivatedAtUtc { get; init; }

    // Phase 12 (SEC-001): whether the terminal is enrolled (has a device secret). DeviceSecret is set only in the answer to the call that
    // enrolled it (register) and is shown once.
    public bool HasSecret { get; init; }
    public string? DeviceSecret { get; init; }
}

public sealed record UpdateDeviceRequest
{
    public string Name { get; init; } = string.Empty;
    public int? StationId { get; init; }
}

public static class DeviceNameRules
{
    public const int MinLength = 2;
    public const int MaxLength = 50;

    public const string Pattern = "^[A-Za-z0-9_-]+$";
}

// Final gap closure (SEC-001): what the owner needs to decide when to turn Security.DeviceCredentialsEnforced on. Only ACTIVE terminals count
// (a deactivated one is refused anyway). ReadyToEnforce = at least one active terminal and every one of them enrolled.
public sealed record DeviceCredentialReadinessDto
{
    public bool Enforced { get; init; }
    public int ActiveDevices { get; init; }
    public int Enrolled { get; init; }
    public int NotEnrolled { get; init; }
    public IReadOnlyList<string> NotEnrolledDevices { get; init; } = Array.Empty<string>();
    public bool ReadyToEnforce { get; init; }
}
