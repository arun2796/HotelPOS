using System.Net;
using System.Net.Sockets;

namespace HotelPOS.Contracts.Common;

/// <summary>Decides whether a server host is on the restaurant's own network. Sign-in sends the password and every later
/// call a bearer token, so the Desktop and Android clients accept plain http only for such hosts and require https otherwise.</summary>
public static class LocalNetwork
{
    private static readonly string[] LanSuffixes = { ".local", ".lan", ".home", ".internal", ".localdomain" };

    /// <summary>True for loopback, private (RFC 1918), CGNAT, link-local and unique-local addresses and for names that cannot be on the internet.</summary>
    public static bool IsLocalNetworkHost(string host)
    {
        var trimmed = host.Trim('[', ']');
        if (IPAddress.TryParse(trimmed, out var ip))
        {
            return IsLocalNetworkAddress(ip);
        }

        var name = trimmed.TrimEnd('.').ToLowerInvariant();
        return name == "localhost"
            || !name.Contains('.', StringComparison.Ordinal)
            || LanSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal));
    }

    private static bool IsLocalNetworkAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        var b = ip.GetAddressBytes();
        return ip.AddressFamily switch
        {
            AddressFamily.InterNetwork =>
                b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] is >= 64 and <= 127),
            AddressFamily.InterNetworkV6 => ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC,
            _ => false,
        };
    }
}
