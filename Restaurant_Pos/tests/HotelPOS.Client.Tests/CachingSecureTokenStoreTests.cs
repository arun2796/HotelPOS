using FluentAssertions;
using HotelPOS.Client.Services;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>PERF: the device credential is read from the Keystore once, not on every API call, and a new enrolment replaces it at once.</summary>
public class CachingSecureTokenStoreTests
{
    private sealed class CountingStore : ISecureTokenStore
    {
        public Guid? Id { get; set; }
        public string? Secret { get; set; }
        public int Reads { get; private set; }
        public ValueTask<string?> GetRefreshTokenAsync() => new("refresh");
        public ValueTask SetRefreshTokenAsync(string? refreshToken) => default;

        public ValueTask<(Guid? DeviceId, string? Secret)> GetDeviceCredentialAsync()
        {
            Reads++;
            return new((Id, Secret));
        }

        public ValueTask SetDeviceCredentialAsync(Guid? deviceId, string? secret)
        {
            Id = deviceId;
            Secret = secret ?? Secret;
            return default;
        }
    }

    [Fact]
    public async Task ReadsTheKeystoreOnce_ThenServesTheCredentialFromMemory()
    {
        var id = Guid.NewGuid();
        var inner = new CountingStore { Id = id, Secret = "s1" };
        var store = new CachingSecureTokenStore(inner);

        for (var i = 0; i < 5; i++)
        {
            (await store.GetDeviceCredentialAsync()).Should().Be((id, "s1"));
        }

        inner.Reads.Should().Be(1);
    }

    [Fact]
    public async Task ANewEnrolmentIsSeenOnTheNextRead()
    {
        var inner = new CountingStore { Id = Guid.NewGuid(), Secret = "old" };
        var store = new CachingSecureTokenStore(inner);
        await store.GetDeviceCredentialAsync();

        var next = Guid.NewGuid();
        await store.SetDeviceCredentialAsync(next, "new");

        (await store.GetDeviceCredentialAsync()).Should().Be((next, "new"));
        (await store.GetRefreshTokenAsync()).Should().Be("refresh");
    }

    [Fact]
    public async Task NothingEnrolledYet_IsNotCached()
    {
        var inner = new CountingStore();
        var store = new CachingSecureTokenStore(inner);

        await store.GetDeviceCredentialAsync();
        await store.GetDeviceCredentialAsync();

        inner.Reads.Should().Be(2);
    }
}
