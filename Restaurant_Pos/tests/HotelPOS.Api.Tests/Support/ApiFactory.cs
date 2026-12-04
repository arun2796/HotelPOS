using System.Net.Http.Headers;
using System.Net.Http.Json;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Infrastructure.Persistence;
using HotelPOS.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace HotelPOS.Api.Tests.Support;

public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminPassword = "Admin@123";
    public const string DemoPassword = "Pass@123";

    private readonly string _connectionString;

    public string MediaPath { get; } = Path.Combine(Path.GetTempPath(), "hotelpos-apitests-media-" + Guid.NewGuid().ToString("N"));

    public ApiFactory()
    {
        _connectionString = TestPostgres.NewDatabase("apitests");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:HotelPOS"] = _connectionString,
            ["Jwt:SigningKey"] = "api-test-signing-key-0123456789-abcdefghijklmnop",
            ["Seed:AdminPassword"] = AdminPassword,
            ["Seed:DemoData"] = "true",
            ["Seed:DemoPassword"] = DemoPassword,
            ["Logging:Directory"] = Path.Combine(Path.GetTempPath(), "hotelpos-test-logs"),
            ["Media:RootPath"] = MediaPath,
            ["Security:RateLimit:MaxPerIp"] = "100",
            ["Security:RateLimit:MaxPerUser"] = "100",
            ["Monitoring:MinFreeDiskMb"] = "0",
            ["Backup:Scheduler"] = "false",
            ["Backup:DefaultPath"] = Path.Combine(MediaPath, "backups"),
            ["Updates:Path"] = Path.Combine(MediaPath, "updates"),
        }));

        // The tests issue their own licence keys for a fixed machine id (see TestLicense).
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<HotelPOS.Application.Common.Interfaces.IMachineIdProvider>();
            services.AddSingleton<HotelPOS.Application.Common.Interfaces.IMachineIdProvider, TestLicense.FixedMachine>();
            services.RemoveAll<HotelPOS.Application.Common.Interfaces.ILicenseTrust>();
            services.AddSingleton<HotelPOS.Application.Common.Interfaces.ILicenseTrust, TestLicense.FixedTrust>();
        });
    }
    // WebApplicationFactory starts the app through the entry point (top-level Program) and finds the host with a
    // process-wide diagnostics hook. Several factories starting at once (one per test class, plus WithWebHostBuilder
    // copies) can pick up each other's host, which then fails with "Cannot access a disposed object: IServiceProvider"
    // in a random class. Host start-up is therefore serialised; the tests themselves still run in parallel.
    private static readonly object StartGate = new();

    protected override IHost CreateHost(IHostBuilder builder)
    {
        lock (StartGate)
        {
            return base.CreateHost(builder);
        }
    }


    // The seeded administrator must change the installer's password before anything else works (the API refuses every
    // call outside /api/auth with PASSWORD_CHANGE_REQUIRED). The tests act as that admin everywhere, so the flag is
    // cleared here as if the first sign-in's password change had happened; SecurityApiTests covers the rule itself.
    public async Task InitializeAsync()
    {
        lock (StartGate)
        {
            _ = Services; // starts the host inside the gate (see CreateHost)
        }

        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Users\" SET \"MustChangePassword\" = FALSE WHERE \"Username\" = 'admin'");
    }

    public new async Task DisposeAsync()
    {
        await using (var scope = Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();
        if (Directory.Exists(MediaPath))
        {
            Directory.Delete(MediaPath, recursive: true);
        }
    }

    public async Task<LoginResponse> LoginAsync(string username, string password, string? deviceName = null)
    {
        using var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
        {
            Username = username,
            Password = password,
            DeviceName = deviceName,
        }, PosJson.Options);
        var body = await response.ReadEnvelopeAsync<LoginResponse>();
        body.Success.Should().BeTrue(body.Message);
        return body.Data!;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _tokenCache = new();

    public void ResetTokens() => _tokenCache.Clear();

    public void ResetRateLimiter()
    {
        try
        {
            Services.GetRequiredService<HotelPOS.Api.Common.LoginRateLimiter>().Reset();
        }
        catch { }
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string username, string password)
    {
        var key = $"{username}:{password}";
        if (!_tokenCache.TryGetValue(key, out var token))
        {
            var login = await LoginAsync(username, password);
            token = login.AccessToken;
            _tokenCache[key] = token;
        }

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // A billing terminal: the user signed in on a named device with a cash shift open there (cash needs one since
    // phase 13). An open shift left by an earlier test of the class is reused.
    public async Task<HttpClient> CreateTerminalClientAsync(string username, string password, string deviceName)
    {
        var login = await LoginAsync(username, password, deviceName);
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        var current = await (await client.GetAsync("/api/shifts/current")).ReadEnvelopeAsync<CashShiftDto?>();
        if (current.Data is null)
        {
            var opened = await (await client.PostAsJsonAsync("/api/shifts", new OpenShiftRequest(), PosJson.Options)).ReadEnvelopeAsync<CashShiftDto>();
            opened.Success.Should().BeTrue(opened.Message);
        }

        return client;
    }

    public HubConnection CreateHubConnection(string? accessToken, Guid? deviceId = null, string? deviceSecret = null) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(Server.BaseAddress, HubRoutes.Restaurant.TrimStart('/')), options =>
            {
                options.HttpMessageHandlerFactory = _ => Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                options.AccessTokenProvider = () => Task.FromResult(accessToken);
                if (deviceId is { } id)
                {
                    options.Headers[HotelPOS.Contracts.Common.PosHeaders.DeviceId] = id.ToString();
                }

                if (deviceSecret is not null)
                {
                    options.Headers[HotelPOS.Contracts.Common.PosHeaders.DeviceSecret] = deviceSecret;
                }
            })
            .AddJsonProtocol(o => PosJson.Apply(o.PayloadSerializerOptions))
            .Build();
}

public static class HttpResponseExtensions
{
    public static async Task<ApiResponse<T>> ReadEnvelopeAsync<T>(this HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(PosJson.Options);
        body.Should().NotBeNull("every API response must use the envelope");
        return body!;
    }
}
