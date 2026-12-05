namespace HotelPOS.Client.Services;

/// <summary>
/// PERF: every API call sends the terminal's id and secret (SEC-001). On Android those live in Keystore-backed SecureStorage, and two
/// decrypting reads per request (four parallel GETs on the home screen = eight Keystore round trips) were paid on every screen load.
/// This wrapper keeps the last device credential in memory. It is only correct when every write goes through the same instance, so
/// register it as the app's single <see cref="ISecureTokenStore"/>. The refresh token is not cached (it is read once per refresh).
/// <para>
/// Concurrency: a cached read is lock-free apart from a short monitor. Every touch of the inner store's device credential goes through one
/// async gate, so (a) concurrent first reads hit the Keystore once, (b) a read never sees half of a re-enrolment (the Maui store writes the
/// id and the secret as two separate entries), and (c) a read that arrives while a re-enrolment is being written waits for it and gets the
/// new secret instead of the old one. A request that had already attached the old secret before the write gets a 401, and its single
/// retry re-reads the credential (<see cref="WebApiClient"/> attaches the headers per attempt).
/// </para>
/// </summary>
public sealed class CachingSecureTokenStore : ISecureTokenStore
{
    private readonly ISecureTokenStore _inner;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _io = new(1, 1);
    private (Guid? DeviceId, string? Secret)? _credential;

    public CachingSecureTokenStore(ISecureTokenStore inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public ValueTask<string?> GetRefreshTokenAsync() => _inner.GetRefreshTokenAsync();

    public ValueTask SetRefreshTokenAsync(string? refreshToken) => _inner.SetRefreshTokenAsync(refreshToken);

    public async ValueTask<(Guid? DeviceId, string? Secret)> GetDeviceCredentialAsync()
    {
        if (TryGetCached(out var cached))
        {
            return cached;
        }

        await _io.WaitAsync();
        try
        {
            // Another caller may have filled the cache (or a write may have finished) while this one waited.
            if (TryGetCached(out cached))
            {
                return cached;
            }

            var read = await _inner.GetDeviceCredentialAsync();
            if (read.DeviceId is not null)
            {
                // Nothing enrolled yet is not cached: the next call asks the store again.
                lock (_gate)
                {
                    _credential = read;
                }
            }

            return read;
        }
        finally
        {
            _io.Release();
        }
    }

    public async ValueTask SetDeviceCredentialAsync(Guid? deviceId, string? secret)
    {
        lock (_gate)
        {
            // Stop serving the old credential at once; readers now queue on the gate until the write below lands.
            _credential = null;
        }

        await _io.WaitAsync();
        try
        {
            lock (_gate)
            {
                _credential = null;
            }

            await _inner.SetDeviceCredentialAsync(deviceId, secret);
        }
        finally
        {
            lock (_gate)
            {
                // The inner store decides what a partial write means (a missing secret keeps the old one), so the next read asks it.
                _credential = null;
            }

            _io.Release();
        }
    }

    private bool TryGetCached(out (Guid? DeviceId, string? Secret) credential)
    {
        lock (_gate)
        {
            if (_credential is { } value)
            {
                credential = value;
                return true;
            }
        }

        credential = default;
        return false;
    }
}
