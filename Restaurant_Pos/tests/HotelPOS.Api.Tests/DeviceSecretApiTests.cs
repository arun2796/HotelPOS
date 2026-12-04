using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Devices;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Api.Tests;

// Phase 19 (SEC-001, Phase 12): the device secret over HTTP. A terminal is enrolled at its first sign-in when its client asks for it, then
// signs in by id + secret; the name is no longer a credential. Enforcement (Security.DeviceCredentialsEnforced) is OFF by default and is
// switched on per test with SQL (the Settings snapshot is per request scope) and always switched off again.
public class DeviceSecretApiTests : IClassFixture<ApiFactory>
{
    private const string EnforcedKey = "Security.DeviceCredentialsEnforced";
    private readonly ApiFactory _factory;

    public DeviceSecretApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static string NewName(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task<HttpResponseMessage> LoginRawAsync(string username, string password, string? name = null, bool enrol = false, Guid? id = null, string? secret = null)
    {
        using var client = _factory.CreateClient();
        return await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
        {
            Username = username,
            Password = password,
            DeviceName = name,
            EnrolDevice = enrol,
            DeviceId = id,
            DeviceSecret = secret,
        }, PosJson.Options);
    }

    private async Task<LoginResponse> LoginOkAsync(string username, string password, string? name = null, bool enrol = false, Guid? id = null, string? secret = null)
    {
        var response = await LoginRawAsync(username, password, name, enrol, id, secret);
        var body = await response.ReadEnvelopeAsync<LoginResponse>();
        body.Success.Should().BeTrue(body.Message);
        return body.Data!;
    }

    private async Task SetEnforcedAsync(bool value)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Settings\" SET \"Value\" = {(value ? "true" : "false")} WHERE \"Key\" = {EnforcedKey}");
    }

    private async Task<HttpClient> AdminAsync() => await _factory.CreateAuthenticatedClientAsync("admin", ApiFactory.AdminPassword);

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response) =>
        (await response.ReadEnvelopeAsync<object>()).Errors.Single().Code;

    [Fact]
    public async Task EnforcementIsOffByDefault_AndASignInWithoutATerminalStillWorks()
    {
        var admin = await AdminAsync();
        var settings = (await (await admin.GetAsync("/api/admin/settings")).ReadEnvelopeAsync<List<SettingDto>>()).Data!;

        settings.Single(s => s.Key == EnforcedKey).Value.Should().Be("false", "enforcement is a rollout switch the owner turns on later");
        (await LoginRawAsync("waiter1", ApiFactory.DemoPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task FirstSignIn_OfAClientThatCanStoreASecret_EnrolsTheTerminal_AndTheSecretIsShownOnce()
    {
        var name = NewName("ENROL");

        var first = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name, enrol: true);

        first.DeviceId.Should().NotBeNull();
        first.DeviceSecret.Should().NotBeNullOrWhiteSpace("the secret is issued when the terminal is enrolled");

        var second = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name, id: first.DeviceId, secret: first.DeviceSecret);

        second.DeviceId.Should().Be(first.DeviceId);
        second.DeviceSecret.Should().BeNull("the secret is shown once; later sign-ins never return it");

        var admin = await AdminAsync();
        var device = (await (await admin.GetAsync($"/api/admin/devices/{first.DeviceId}")).ReadEnvelopeAsync<DeviceDto>()).Data!;
        device.HasSecret.Should().BeTrue();
        device.DeviceSecret.Should().BeNull("only the hash is stored and the secret is never listed");
    }

    [Fact]
    public async Task AnOlderClient_ThatDoesNotAskToEnrol_GetsNoSecret_WhileEnforcementIsOff()
    {
        var name = NewName("LEGACY");

        var first = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name);
        var again = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name);

        first.DeviceSecret.Should().BeNull("a client that cannot store the secret must not be locked out by one it never saw");
        again.DeviceId.Should().Be(first.DeviceId);
    }

    [Fact]
    public async Task AnEnrolledTerminal_SignedInByNameAlone_OrWithAWrongSecret_Gets401()
    {
        var name = NewName("NAMEONLY");
        var enrolled = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name, enrol: true);

        var byName = await LoginRawAsync("waiter1", ApiFactory.DemoPassword, name);
        var wrongSecret = await LoginRawAsync("waiter1", ApiFactory.DemoPassword, name, id: enrolled.DeviceId, secret: "not-the-secret");
        var noSecret = await LoginRawAsync("waiter1", ApiFactory.DemoPassword, name, id: enrolled.DeviceId);

        foreach (var response in new[] { byName, wrongSecret, noSecret })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(response)).Should().Be(ErrorCodes.DeviceSecretInvalid);
        }

        // A renamed client cannot shed the terminal either: the id and secret identify it, not the name.
        var renamed = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, NewName("RENAMED"), id: enrolled.DeviceId, secret: enrolled.DeviceSecret);
        renamed.DeviceId.Should().Be(enrolled.DeviceId);
    }

    [Fact]
    public async Task ADeactivatedDevice_IsRefusedWithDeviceDisabled403_EvenWithItsSecret()
    {
        var name = NewName("DISABLED");
        var enrolled = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name, enrol: true);
        var admin = await AdminAsync();
        (await admin.PostAsync($"/api/admin/devices/{enrolled.DeviceId}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await LoginRawAsync("waiter1", ApiFactory.DemoPassword, name, id: enrolled.DeviceId, secret: enrolled.DeviceSecret);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "DEVICE_DISABLED stays 403 (ruling in doc 32)");
        (await ErrorCodeAsync(response)).Should().Be(ErrorCodes.DeviceDisabled);
    }

    [Fact]
    public async Task AdminReset_ClearsTheSecret_RevokesItsSessions_AndTheTerminalEnrolsAgainWithANewSecret()
    {
        var name = NewName("RESET");
        var enrolled = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name, enrol: true);
        var admin = await AdminAsync();

        // A manager cannot reset (devices.manage is Admin only); nothing changes.
        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        (await manager.PostAsync($"/api/admin/devices/{enrolled.DeviceId}/reset-secret", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await admin.PostAsync($"/api/admin/devices/{enrolled.DeviceId}/reset-secret", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var device = (await (await admin.GetAsync($"/api/admin/devices/{enrolled.DeviceId}")).ReadEnvelopeAsync<DeviceDto>()).Data!;
        device.HasSecret.Should().BeFalse();

        using var anonymous = _factory.CreateClient();
        var refresh = await anonymous.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest { RefreshToken = enrolled.RefreshToken }, PosJson.Options);
        refresh.StatusCode.Should().NotBe(HttpStatusCode.OK, "the reset revokes the terminal's refresh tokens");

        // The old secret is dead; the terminal enrols again and gets a different one.
        var reEnrolled = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name, enrol: true, id: enrolled.DeviceId, secret: enrolled.DeviceSecret);
        reEnrolled.DeviceSecret.Should().NotBeNullOrWhiteSpace().And.NotBe(enrolled.DeviceSecret);
        var oldSecret = await LoginRawAsync("waiter1", ApiFactory.DemoPassword, name, id: enrolled.DeviceId, secret: enrolled.DeviceSecret);
        oldSecret.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginRawAsync("waiter1", ApiFactory.DemoPassword, name, id: enrolled.DeviceId, secret: reEnrolled.DeviceSecret)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ResetOfAnUnknownDevice_Is404()
    {
        var admin = await AdminAsync();

        (await admin.PostAsync($"/api/admin/devices/{Guid.NewGuid()}/reset-secret", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TwoFirstSignIns_OnOneLegacyRow_EnrolExactlyOne_AndTheOtherIsRefusedNot500()
    {
        var name = NewName("RACE");
        await LoginOkAsync("waiter1", ApiFactory.DemoPassword, name); // the legacy row: a name with no secret

        var both = await Task.WhenAll(
            LoginRawAsync("waiter1", ApiFactory.DemoPassword, name, enrol: true),
            LoginRawAsync("waiter2", ApiFactory.DemoPassword, name, enrol: true));

        var winners = new List<LoginResponse>();
        foreach (var response in both)
        {
            if (response.StatusCode == HttpStatusCode.OK)
            {
                winners.Add((await response.ReadEnvelopeAsync<LoginResponse>()).Data!);
            }
            else
            {
                response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the loser of the race is told its secret is invalid");
                (await ErrorCodeAsync(response)).Should().Be(ErrorCodes.DeviceSecretInvalid);
            }
        }

        winners.Should().ContainSingle("exactly one sign-in enrols the terminal");
        winners[0].DeviceSecret.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task EnforcedMode_RefusesASignInWithoutATerminal_AndLetsOnlyAnAdministratorEnrol()
    {
        // Enrol the admin's own terminal first: in enforced mode every call needs a terminal, even the one that switches it off again.
        var adminTerminal = NewName("ADMINPC");
        var adminLogin = await LoginOkAsync("admin", ApiFactory.AdminPassword, adminTerminal, enrol: true);
        var waiterTerminal = NewName("NEWPOS");
        var legacyToken = (await LoginOkAsync("waiter2", ApiFactory.DemoPassword)).AccessToken;
        try
        {
            await SetEnforcedAsync(true);

            var noTerminal = await LoginRawAsync("waiter1", ApiFactory.DemoPassword);
            noTerminal.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(noTerminal)).Should().Be(ErrorCodes.DeviceNotEnrolled);

            var waiterEnrol = await LoginRawAsync("waiter1", ApiFactory.DemoPassword, waiterTerminal, enrol: true);
            waiterEnrol.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a new terminal is enrolled only while an administrator signs in on it");
            (await ErrorCodeAsync(waiterEnrol)).Should().Be(ErrorCodes.DeviceNotEnrolled);

            var adminEnrols = await LoginOkAsync("admin", ApiFactory.AdminPassword, waiterTerminal, enrol: true);
            adminEnrols.DeviceSecret.Should().NotBeNullOrWhiteSpace();

            // Once enrolled, the waiter signs in on that terminal with its credentials.
            (await LoginRawAsync("waiter1", ApiFactory.DemoPassword, waiterTerminal, id: adminEnrols.DeviceId, secret: adminEnrols.DeviceSecret))
                .StatusCode.Should().Be(HttpStatusCode.OK);

            // SEC-001(a): a token issued without a terminal (transition mode) stops working once enforcement is on; one with a terminal keeps working.
            using var legacy = _factory.CreateClient();
            legacy.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", legacyToken);
            var refused = await legacy.GetAsync("/api/tables");
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(refused)).Should().Be(ErrorCodes.DeviceNotEnrolled);

            using var withTerminal = _factory.CreateClient();
            withTerminal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminLogin.AccessToken);
            withTerminal.DefaultRequestHeaders.Add(PosHeaders.DeviceSecret, adminLogin.DeviceSecret); // enforced mode: an enrolled terminal presents its secret on every call
            (await withTerminal.GetAsync("/api/tables")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await SetEnforcedAsync(false);
        }
    }
}
