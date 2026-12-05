using System.Collections.Concurrent;
using System.Net;
using FluentAssertions;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>
/// Android audit (item 5): the in-memory device credential cache under concurrent API calls. Parallel first reads touch the Keystore once,
/// a re-enrolment that lands while requests are in flight is never seen half-written (new id + old secret), reads that arrive during the
/// write get the new secret, and a burst of 401s after a replacement costs one token refresh, not one per request.
/// </summary>
public class DeviceCredentialConcurrencyTests
{
    /// <summary>Like the Maui store: id and secret are two separate async writes/reads, with a real yield in between.</summary>
    private sealed class SlowTwoKeyStore : ISecureTokenStore
    {
        private volatile string? _id;
        private volatile string? _secret;
        private int _reads;

        public SlowTwoKeyStore(Guid id, string secret)
        {
            _id = id.ToString();
            _secret = secret;
        }

        public int Reads => Volatile.Read(ref _reads);
        public ValueTask<string?> GetRefreshTokenAsync() => new("refresh");
        public ValueTask SetRefreshTokenAsync(string? refreshToken) => default;

        public async ValueTask<(Guid? DeviceId, string? Secret)> GetDeviceCredentialAsync()
        {
            Interlocked.Increment(ref _reads);
            var id = _id;
            await Task.Delay(5);
            var secret = _secret;
            return (Guid.TryParse(id, out var parsed) ? parsed : null, secret);
        }

        public async ValueTask SetDeviceCredentialAsync(Guid? deviceId, string? secret)
        {
            _id = deviceId?.ToString();
            await Task.Delay(20);
            if (!string.IsNullOrEmpty(secret))
            {
                _secret = secret;
            }
        }
    }

    [Fact]
    public async Task ParallelFirstReads_HitTheKeystoreOnce()
    {
        var id = Guid.NewGuid();
        var inner = new SlowTwoKeyStore(id, "s1");
        var store = new CachingSecureTokenStore(inner);

        var reads = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(async () => await store.GetDeviceCredentialAsync())));

        reads.Should().AllSatisfy(r => r.Should().Be((id, "s1")));
        inner.Reads.Should().Be(1);
    }

    [Fact]
    public async Task ReEnrolmentDuringParallelReads_NeverYieldsAMixedCredential_AndLaterReadsSeeTheNewOne()
    {
        var oldId = Guid.NewGuid();
        var newId = Guid.NewGuid();
        var inner = new SlowTwoKeyStore(oldId, "old-secret");
        var store = new CachingSecureTokenStore(inner);
        await store.GetDeviceCredentialAsync();

        var seen = new ConcurrentBag<(Guid? Id, string? Secret)>();
        using var stop = new CancellationTokenSource();
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                seen.Add(await store.GetDeviceCredentialAsync());
                await Task.Yield();
            }
        })).ToArray();

        await Task.Delay(10);
        await store.SetDeviceCredentialAsync(newId, "new-secret");
        var afterWrite = await store.GetDeviceCredentialAsync();
        await Task.Delay(10);
        stop.Cancel();
        await Task.WhenAll(readers);

        afterWrite.Should().Be((newId, "new-secret"));
        seen.Should().OnlyContain(c => (c.Id == oldId && c.Secret == "old-secret") || (c.Id == newId && c.Secret == "new-secret"),
            "a request must never carry the new id with the old secret (or the reverse)");
        (await store.GetDeviceCredentialAsync()).Should().Be((newId, "new-secret"));
    }

    [Fact]
    public async Task AReadThatArrivesWhileTheNewSecretIsBeingWritten_WaitsForIt()
    {
        var newId = Guid.NewGuid();
        var inner = new SlowTwoKeyStore(Guid.NewGuid(), "old-secret");
        var store = new CachingSecureTokenStore(inner);
        await store.GetDeviceCredentialAsync();

        var write = store.SetDeviceCredentialAsync(newId, "new-secret").AsTask();
        var read = await store.GetDeviceCredentialAsync();
        await write;

        read.Should().Be((newId, "new-secret"));
    }

    // ---- the HTTP side: one refresh for a burst of 401s, and the retry carries the replaced secret ----

    private sealed class CountingTransport : ISessionTransport
    {
        private int _refreshes;
        public int Refreshes => Volatile.Read(ref _refreshes);

        public Task<ApiResult<LoginResponse>> SignInAsync(LoginRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(ApiResult<LoginResponse>.Ok(Login("token-0"), HttpStatusCode.OK));

        public async Task<ApiResult<LoginResponse>> RefreshAsync(CancellationToken cancellationToken)
        {
            var n = Interlocked.Increment(ref _refreshes);
            await Task.Delay(20, cancellationToken);
            return ApiResult<LoginResponse>.Ok(Login($"token-{n}"), HttpStatusCode.OK);
        }

        public Task SignOutAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private static LoginResponse Login(string token) => new()
        {
            AccessToken = token,
            AccessTokenExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            User = new CurrentUserDto { Id = 1, Username = "w1", DisplayName = "Waiter", Roles = new[] { "Waiter" }, Permissions = Array.Empty<string>() },
        };
    }

    /// <summary>The server after a re-enrolment: only the new secret is accepted.</summary>
    private sealed class SecretCheckingHandler : HttpMessageHandler
    {
        public string ValidSecret { get; set; } = "new-secret";
        public ConcurrentBag<string?> SentSecrets { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var secret = request.Headers.TryGetValues(PosHeaders.DeviceSecret, out var values) ? values.Single() : null;
            SentSecrets.Add(secret);
            await Task.Delay(5, cancellationToken);
            return secret == ValidSecret
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"success\":true,\"message\":\"\",\"data\":null,\"errors\":[]}", System.Text.Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"success\":false,\"message\":\"bad secret\",\"data\":null,\"errors\":[{\"code\":\"DEVICE_SECRET_INVALID\",\"message\":\"bad secret\"}]}", System.Text.Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task InFlightRequestsWithTheOldSecret_RetryOnceWithTheNewOne_AndShareASingleRefresh()
    {
        var id = Guid.NewGuid();
        var inner = new SlowTwoKeyStore(id, "old-secret");
        var store = new CachingSecureTokenStore(inner);
        var transport = new CountingTransport();
        var host = new FakeClientHost();
        var auth = new WebAuthState(transport, host);
        (await auth.SignInAsync("w1", "pw", "phone", DeviceType.Waiter)).Success.Should().BeTrue();
        var handler = new SecretCheckingHandler();
        var api = new WebApiClient(new HttpClient(handler), host, auth, store);
        await store.GetDeviceCredentialAsync(); // the old secret is cached

        // Twelve calls leave with the cached old secret; the re-enrolment lands while they are on the wire.
        var calls = Enumerable.Range(0, 12).Select(_ => api.GetAsync<object>("api/tables")).ToArray();
        await store.SetDeviceCredentialAsync(id, "new-secret");
        var results = await Task.WhenAll(calls);

        results.Should().OnlyContain(r => r.Success, "each 401 is retried once and the retry re-reads the replaced secret");
        transport.Refreshes.Should().Be(1, "parallel 401s share one refresh instead of a storm");
        auth.IsSignedIn.Should().BeTrue();
    }
}
