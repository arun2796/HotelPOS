using System.Security.Cryptography;
using System.Text;
using HotelPOS.Domain.Identity;

namespace HotelPOS.Application.Features.Devices;

// Phase 12 (SEC-001): the server-issued credential of a terminal. The secret is 256 random bits (base64url), so a plain SHA-256 of it is
// enough to store (there is nothing to brute-force); it is compared in constant time. Only the hash is kept; the secret is handed to
// the terminal once.
internal static class DeviceCredentials
{
    public static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    public static bool Matches(Device device, string? secret)
    {
        if (!device.HasSecret || string.IsNullOrEmpty(secret))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(device.SecretHash!),
            Encoding.ASCII.GetBytes(Hash(secret)));
    }

    // Gives the device a fresh secret and returns it in clear (to be shown once).
    public static string Enrol(Device device, DateTime nowUtc)
    {
        var secret = NewSecret();
        device.SetSecretHash(Hash(secret), nowUtc);
        return secret;
    }
}
