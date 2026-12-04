using System.Net;
using FluentAssertions;
using HotelPOS.Client.Services;
using HotelPOS.Client.Tests.Support;
using HotelPOS.Contracts.Common;
using NSubstitute;
using Xunit;

namespace HotelPOS.Client.Tests;

/// <summary>Final gap closure (SEC-001): the shared HTTP client (Android) presents the terminal's id and secret on every API call, as the
/// desktop does, so the server can verify them on HTTP as well as on the hub handshake. A host with no store, or a store that fails,
/// sends neither and the call still goes out (the server decides; transition mode allows it).</summary>
public class DeviceCredentialHeadersTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"success\":true,\"message\":\"\",\"data\":null,\"errors\":[]}", System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class Store : ISecureTokenStore
    {
        public Guid? Id { get; init; }
        public string? Secret { get; init; }
        public bool Throws { get; init; }
        public ValueTask<string?> GetRefreshTokenAsync() => new((string?)null);
        public ValueTask SetRefreshTokenAsync(string? refreshToken) => default;

        public ValueTask<(Guid? DeviceId, string? Secret)> GetDeviceCredentialAsync() =>
            Throws ? throw new InvalidOperationException("keystore locked") : new((Id, Secret));
    }

    private static WebApiClient ClientFor(CapturingHandler handler, ISecureTokenStore? store)
    {
        var host = new FakeClientHost();
        var auth = new WebAuthState(Substitute.For<ISessionTransport>(), host);
        return new WebApiClient(new HttpClient(handler), host, auth, store);
    }

    private static string? Header(HttpRequestMessage request, string name) =>
        request.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    [Fact]
    public async Task EveryCall_CarriesTheDeviceIdAndSecret_WhenTheStoreHoldsThem()
    {
        var id = Guid.NewGuid();
        var handler = new CapturingHandler();
        var api = ClientFor(handler, new Store { Id = id, Secret = "secret-for-test" });

        await api.GetAsync<object>("api/tables");
        await api.PostAsync<object>("api/orders", new { }, Guid.NewGuid());
        await api.GetBytesAsync("api/print/kot/1.pdf");

        handler.Requests.Should().HaveCount(3);
        foreach (var request in handler.Requests)
        {
            Header(request, PosHeaders.DeviceId).Should().Be(id.ToString());
            Header(request, PosHeaders.DeviceSecret).Should().Be("secret-for-test");
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WithoutAStoreOrWithAnUnreadableOne_NoDeviceHeadersAreSent_AndTheCallStillGoesOut(bool hasStore, bool storeThrows)
    {
        var handler = new CapturingHandler();
        ISecureTokenStore? store = hasStore || storeThrows ? new Store { Throws = storeThrows } : null;
        var api = ClientFor(handler, store);

        await api.GetAsync<object>("api/tables");

        var request = handler.Requests.Should().ContainSingle().Subject;
        Header(request, PosHeaders.DeviceId).Should().BeNull();
        Header(request, PosHeaders.DeviceSecret).Should().BeNull();
    }
}
