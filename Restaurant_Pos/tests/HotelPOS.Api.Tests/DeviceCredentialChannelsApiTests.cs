using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HotelPOS.Api.Tests.Support;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Devices;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Api.Tests;

// Final gap closure (SEC-001): the device credential is checked on BOTH channels the same way.
//   * transition mode (Security.DeviceCredentialsEnforced = false, the default): a presented secret must be the right one, a missing one is allowed,
//     a terminal with no secret (legacy row) is allowed;
//   * enforced mode: an enrolled terminal must present its secret on every API call and on the hub handshake, a terminal with no secret is refused.
// A deactivated terminal is refused on both channels (HTTP 403 DEVICE_DISABLED, hub negotiate refused) even with the right secret.
// Enforcement is switched with SQL (the setting is read per request scope) and always switched off again.
public class DeviceCredentialChannelsApiTests : IClassFixture<ApiFactory>
{
    private const string EnforcedKey = "Security.DeviceCredentialsEnforced";
    private readonly ApiFactory _factory;

    public DeviceCredentialChannelsApiTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static string NewName(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8];

    private async Task<LoginResponse> LoginOkAsync(string username, string password, string? name = null, bool enrol = false, Guid? id = null, string? secret = null)
    {
        using var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
        {
            Username = username, Password = password, DeviceName = name, EnrolDevice = enrol, DeviceId = id, DeviceSecret = secret,
        }, PosJson.Options);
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

    private HttpClient Client(string token, string? secret)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (secret is not null)
        {
            client.DefaultRequestHeaders.Add(PosHeaders.DeviceSecret, secret);
        }

        return client;
    }

    private async Task<(LoginResponse Login, string Secret)> EnrolledWaiterAsync(string prefix)
    {
        var login = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, NewName(prefix), enrol: true);
        return (login, login.DeviceSecret!);
    }

    // ---- HTTP channel -------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Http_TransitionMode_AWrongSecretIsRefused_ARightOrMissingOneIsAllowed()
    {
        var (login, secret) = await EnrolledWaiterAsync("HTTP");

        using var right = Client(login.AccessToken, secret);
        using var none = Client(login.AccessToken, null);
        using var wrong = Client(login.AccessToken, "not-the-secret");

        (await right.GetAsync("/api/tables")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await none.GetAsync("/api/tables")).StatusCode.Should().Be(HttpStatusCode.OK, "transition mode: older clients that never send the secret keep working");
        var refused = await wrong.GetAsync("/api/tables");
        refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(refused)).Should().Be(ErrorCodes.DeviceSecretInvalid);
    }

    [Fact]
    public async Task Http_EnforcedMode_AnEnrolledTerminalMustPresentItsSecretOnEveryCall()
    {
        var (login, secret) = await EnrolledWaiterAsync("HTTPENF");
        try
        {
            await SetEnforcedAsync(true);
            using var right = Client(login.AccessToken, secret);
            using var none = Client(login.AccessToken, null);
            using var wrong = Client(login.AccessToken, "not-the-secret");

            (await right.GetAsync("/api/tables")).StatusCode.Should().Be(HttpStatusCode.OK);
            foreach (var client in new[] { none, wrong })
            {
                var refused = await client.GetAsync("/api/tables");
                refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                (await ErrorCodeAsync(refused)).Should().Be(ErrorCodes.DeviceSecretInvalid);
            }
        }
        finally
        {
            await SetEnforcedAsync(false);
        }
    }

    [Fact]
    public async Task Http_LegacyTerminalWithoutASecret_IsAllowedInTransition_AndRefusedOnceEnforced()
    {
        var legacy = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, NewName("LEGACYTOK")); // no EnrolDevice: the row never gets a secret
        legacy.DeviceId.Should().NotBeNull();
        legacy.DeviceSecret.Should().BeNull();
        try
        {
            using var client = Client(legacy.AccessToken, null);
            (await client.GetAsync("/api/tables")).StatusCode.Should().Be(HttpStatusCode.OK, "transition mode keeps pre-enrolment terminals working");

            await SetEnforcedAsync(true);
            var refused = await client.GetAsync("/api/tables");
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(refused)).Should().Be(ErrorCodes.DeviceNotEnrolled);
        }
        finally
        {
            await SetEnforcedAsync(false);
        }
    }

    [Fact]
    public async Task Http_AfterAnAdministratorResetsTheSecret_TheOldSecretAndTokenOpenNothingOnceEnforced()
    {
        var (login, oldSecret) = await EnrolledWaiterAsync("HTTPRESET");
        var admin = await AdminAsync();
        (await admin.PostAsync($"/api/admin/devices/{login.DeviceId}/reset-secret", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        try
        {
            await SetEnforcedAsync(true);
            using var stale = Client(login.AccessToken, oldSecret);
            var refused = await stale.GetAsync("/api/tables");
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await ErrorCodeAsync(refused)).Should().Be(ErrorCodes.DeviceNotEnrolled);
        }
        finally
        {
            await SetEnforcedAsync(false);
        }
    }

    [Fact]
    public async Task Http_ADeactivatedTerminal_IsRefusedEvenWithItsRightSecret()
    {
        var (login, secret) = await EnrolledWaiterAsync("HTTPOFF");
        using var client = Client(login.AccessToken, secret);
        (await client.GetAsync("/api/tables")).StatusCode.Should().Be(HttpStatusCode.OK);

        var admin = await AdminAsync();
        (await admin.PostAsync($"/api/admin/devices/{login.DeviceId}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var refused = await client.GetAsync("/api/tables");
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeAsync(refused)).Should().Be(ErrorCodes.DeviceDisabled);
    }

    // ---- SignalR channel ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Hub_TransitionMode_RightSecretAndMissingSecretConnect_AWrongSecretIsRefused()
    {
        var (login, secret) = await EnrolledWaiterAsync("HUB");

        await using var right = _factory.CreateHubConnection(login.AccessToken, login.DeviceId, secret);
        await right.StartAsync();
        right.State.Should().Be(Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected);

        await using var none = _factory.CreateHubConnection(login.AccessToken);
        await none.StartAsync();
        none.State.Should().Be(Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected);

        await using var wrong = _factory.CreateHubConnection(login.AccessToken, login.DeviceId, "not-the-secret");
        await RefusedAsync(wrong);
    }

    [Fact]
    public async Task Hub_EnforcedMode_AnEnrolledTerminalMustPresentItsSecretOnTheHandshake()
    {
        var (login, secret) = await EnrolledWaiterAsync("HUBENF");
        try
        {
            await SetEnforcedAsync(true);

            await using var right = _factory.CreateHubConnection(login.AccessToken, login.DeviceId, secret);
            await right.StartAsync();
            right.State.Should().Be(Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected);

            await using var none = _factory.CreateHubConnection(login.AccessToken, login.DeviceId);
            await RefusedAsync(none);
            await using var wrong = _factory.CreateHubConnection(login.AccessToken, login.DeviceId, "not-the-secret");
            await RefusedAsync(wrong);
        }
        finally
        {
            await SetEnforcedAsync(false);
        }
    }

    [Fact]
    public async Task Hub_ADeactivatedTerminal_IsRefusedEvenWithItsRightSecret()
    {
        var (login, secret) = await EnrolledWaiterAsync("HUBOFF");
        var admin = await AdminAsync();
        (await admin.PostAsync($"/api/admin/devices/{login.DeviceId}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        await using var connection = _factory.CreateHubConnection(login.AccessToken, login.DeviceId, secret);
        await RefusedAsync(connection);
    }

    private static async Task RefusedAsync(Microsoft.AspNetCore.SignalR.Client.HubConnection connection)
    {
        // Refused at the negotiate step (HTTP error) or closed right after the handshake: either way it must not stay connected.
        try
        {
            await connection.StartAsync();
        }
        catch (HttpRequestException)
        {
            return;
        }
        catch (Exception)
        {
            return;
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (connection.State == Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        connection.State.Should().NotBe(Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected, "the server refuses this terminal");
    }

    // ---- Readiness view -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CredentialReadiness_ListsWhichActiveTerminalsAreEnrolled_AndIsAdminOnly()
    {
        var enrolled = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, NewName("READY"), enrol: true);
        var legacyName = NewName("NOTREADY");
        var legacy = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, legacyName);
        var offName = NewName("OFFREADY");
        var off = await LoginOkAsync("waiter1", ApiFactory.DemoPassword, offName);
        var admin = await AdminAsync();
        (await admin.PostAsync($"/api/admin/devices/{off.DeviceId}/deactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var manager = await _factory.CreateAuthenticatedClientAsync("manager1", ApiFactory.DemoPassword);
        (await manager.GetAsync("/api/admin/devices/credential-readiness")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var report = (await (await admin.GetAsync("/api/admin/devices/credential-readiness")).ReadEnvelopeAsync<DeviceCredentialReadinessDto>()).Data!;

        report.Enforced.Should().BeFalse("enforcement stays off until the owner decides");
        report.ActiveDevices.Should().Be(report.Enrolled + report.NotEnrolled);
        report.NotEnrolledDevices.Should().Contain(legacyName.ToUpperInvariant()).And.NotContain(offName.ToUpperInvariant(), "a deactivated terminal does not block the rollout");
        report.NotEnrolledDevices.Should().HaveCount(report.NotEnrolled);
        report.Enrolled.Should().BeGreaterThanOrEqualTo(1);
        report.ReadyToEnforce.Should().Be(report.NotEnrolled == 0 && report.ActiveDevices > 0);
        report.NotEnrolledDevices.Should().NotContain(enrolled.DeviceId!.Value.ToString());
        legacy.DeviceId.Should().NotBeNull();
    }
}
