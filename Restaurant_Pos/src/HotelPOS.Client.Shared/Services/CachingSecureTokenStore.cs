namespace HotelPOS.Client.Services;

/// <summary>
/// PERF: every API call sends the terminal's id and secret (SEC-001). On Android those live in Keystore-backed SecureStorage, and two
/// decrypting reads per request (four parallel GETs on the home screen = eight Keystore round trips) were paid on every screen load.
/// This wrapper keeps the last device credential in memory. It is only correct when every write goes through the same instance, so
/// register it as the app's single <see cref="ISecureTokenStore"/>. The refresh token is not cached (it is read once per refresh).
/// </summary>
public sealed class CachingSecureTokenStore : ISecureTokenStore
{
    private readonly ISecureTokenStore _inner;
    private readonly object _gate = new();
    private (Guid? DeviceId, string? Secret)? _credential;
    private int _version;

    public CachingSecureTokenStore(ISecureTokenStore inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public ValueTask<string?> GetRefreshTokenAsync() => _inner.GetRefreshTokenAsync();

    public ValueTask SetRefreshTokenAsync(string? refreshToken) => _inner.SetRefreshTokenAsync(refreshToken);

    public async ValueTask<(Guid? DeviceId, string? Secret)> GetDeviceCredentialAsync()
    {
        int version;
        lock (_gate)
        {
            if (_credential is { } cached)
            {
                return cached;
            }

            version = _version;
        }

        var read = await _inner.GetDeviceCredentialAsync();
        lock (_gate)
        {
            // Nothing enrolled yet: read again next time. A write that happened while this read ran wins over it.
            if (read.DeviceId is not null && version == _version)
            {
                _credential = read;
            }
        }

        return read;
    }

    public async ValueTask SetDeviceCredentialAsync(Guid? deviceId, string? secret)
    {
        lock (_gate)
        {
            _version++;
            _credential = null;
        }

        await _inner.SetDeviceCredentialAsync(deviceId, secret);
        lock (_gate)
        {
            // The inner store decides what a partial write means (a missing secret keeps the old one), so the next read asks it.
            _version++;
            _credential = null;
        }
    }
}
