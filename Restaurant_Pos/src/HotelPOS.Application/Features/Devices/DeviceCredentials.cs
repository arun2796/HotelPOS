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

    // Phase 12 gap: two terminals signing in at once on one unenrolled row must not both enrol (the second secret used to win and
    // lock the first client out). The claim is one conditional UPDATE on "no secret yet": exactly one caller gets the secret, the
    // other gets null and is refused. The tracked entity is brought in line so the later SaveChanges writes the same values.
    public static async Task<string?> TryEnrolAsync(HotelPOS.Application.Common.Interfaces.IAppDbContext db, Device device, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var secret = NewSecret();
        var hash = Hash(secret);
        if (db.Entry(device).State == Microsoft.EntityFrameworkCore.EntityState.Added)
        {
            // Not stored yet: the unique name index serialises two concurrent first inserts.
            device.SetSecretHash(hash, nowUtc);
            return secret;
        }

        var id = device.Id;
        var rows = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ExecuteUpdateAsync(
            db.Devices.Where(d => d.Id == id && (d.SecretHash == null || d.SecretHash == "")),
            s => s.SetProperty(d => d.SecretHash, hash).SetProperty(d => d.SecretIssuedAt, (DateTime?)nowUtc),
            cancellationToken);
        if (rows == 0)
        {
            return null;
        }

        device.SetSecretHash(hash, nowUtc);
        return secret;
    }

    // Gives the device a fresh secret and returns it in clear (to be shown once).
    public static string Enrol(Device device, DateTime nowUtc)
    {
        var secret = NewSecret();
        device.SetSecretHash(Hash(secret), nowUtc);
        return secret;
    }
}

// Public door to the check for the API layer (the hub handshake).
public static class DeviceSecrets
{
    public static bool Matches(Device device, string? secret) => DeviceCredentials.Matches(device, secret);
}
