using System.Globalization;

namespace HotelPOS.Api.Hubs;

public static class HubGroups
{
    public static string Role(string role) => "role:" + role.ToLowerInvariant();

    // SEC-003: one group per permission a connection's user currently holds.
    public static string Permission(string permission) => "perm:" + permission;

    public static string User(int userId) => "user:" + userId.ToString(CultureInfo.InvariantCulture);

    public static string Device(Guid deviceId) => "device:" + deviceId.ToString("N");

    public static string Station(int stationId) => "station:" + stationId.ToString(CultureInfo.InvariantCulture);
}
