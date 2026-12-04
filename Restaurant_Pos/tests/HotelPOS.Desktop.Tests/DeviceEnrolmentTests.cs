using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Devices;
using HotelPOS.Contracts.Menu;
using HotelPOS.Desktop.Modules.Admin;
using HotelPOS.Desktop.Modules.Auth;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;

namespace HotelPOS.Desktop.Tests;

// Phase 19 wave B: device enrolment on the client (Phase 12, SEC-001) - the secret the server issues once, its reuse at every sign-in, what an
// administrator sees and what happens when the secret is reset.
public sealed class DeviceEnrolmentTests
{
    private readonly IAuthApi _authApi = Substitute.For<IAuthApi>();
    private readonly ISystemApi _systemApi = Substitute.For<ISystemApi>();
    private readonly InMemorySecureStore _store = new();
    private readonly InMemorySettings _settings = InMemorySettings.Configured();
    private readonly IAppNavigator _navigator = Substitute.For<IAppNavigator>();

    [Fact]
    public async Task TheSecretIssuedOnEnrolment_IsKeptInTheSecureStore_AndSentAtTheNextSignIn()
    {
        var first = TestData.Login(deviceId: Guid.NewGuid()) with { DeviceSecret = "issued-once" };
        _authApi.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(first));
        var vm = Login();

        await vm.LoginCommand.ExecuteAsync(null);

        _authApi.ReceivedCalls().Select(c => (LoginRequest)c.GetArguments()[0]!).Single().EnrolDevice.Should().BeTrue();
        _authApi.ReceivedCalls().Select(c => (LoginRequest)c.GetArguments()[0]!).Single().DeviceSecret.Should().BeNull("a terminal that has never enrolled has no secret to send");
        _store.Load(LoginViewModel.DeviceSecretKey).Should().Be("issued-once");
        _settings.Current.DeviceId.Should().Be(first.DeviceId);

        // Second sign-in on the same terminal: the stored secret goes with the request; the server does not issue another, so the store is untouched.
        _authApi.ClearReceivedCalls();
        _authApi.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Ok(TestData.Login(deviceId: first.DeviceId)));
        var again = Login();
        await again.LoginCommand.ExecuteAsync(null);

        await _authApi.Received(1).LoginAsync(Arg.Is<LoginRequest>(r => r.DeviceSecret == "issued-once" && r.EnrolDevice), Arg.Any<CancellationToken>());
        _store.Load(LoginViewModel.DeviceSecretKey).Should().Be("issued-once");
    }

    [Fact]
    public async Task TheSecret_NeverGoesIntoTheSettingsFile()
    {
        _authApi.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<LoginResponse>.Ok(TestData.Login(deviceId: Guid.NewGuid()) with { DeviceSecret = "issued-once" }));

        await Login().LoginCommand.ExecuteAsync(null);

        System.Text.Json.JsonSerializer.Serialize(_settings.Current).Should().NotContain("issued-once");
    }

    [Theory]
    [InlineData(ErrorCodes.DeviceSecretInvalid, "Ask an administrator to reset this terminal in Devices")]
    [InlineData(ErrorCodes.DeviceNotEnrolled, "An administrator must sign in on it once to register it")]
    public async Task ARefusedDevice_IsExplainedInWords_NotWithTheCode(string code, string expected)
    {
        _authApi.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(ApiResult<LoginResponse>.Fail(code, code));
        var vm = Login();
        vm.Password = "secret";

        await vm.LoginCommand.ExecuteAsync(null);

        vm.ErrorMessage.Should().Contain(expected);
        vm.Password.Should().BeEmpty();
        _store.Load(LoginViewModel.DeviceSecretKey).Should().BeNull();
        await _navigator.DidNotReceive().ShowShellAsync();
    }

    [Fact]
    public async Task ResetSecret_AsksFirst_ThenClearsTheSelectedTerminal_AndReloadsTheList()
    {
        var (vm, api, dialogs, notifications, id) = await OpenDevicesAsync(hasSecret: true);
        dialogs.ConfirmAsync("Reset terminal secret", Arg.Is<string>(m => m.Contains("Register 1")), "Reset secret", Arg.Any<string>(), true).Returns(true);
        api.ResetSecretAsync(id, Arg.Any<CancellationToken>()).Returns(ApiResult<DeviceDto>.Ok(null));
        api.ClearReceivedCalls();

        await vm.ResetSecretCommand.ExecuteAsync(null);

        await api.Received(1).ResetSecretAsync(id, Arg.Any<CancellationToken>());
        notifications.Received(1).Success(Arg.Is<string>(m => m.Contains("Register 1") && m.Contains("enrols again")));
        await api.Received().ListAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResetSecret_WhenDeclined_ChangesNothing()
    {
        var (vm, api, dialogs, _, _) = await OpenDevicesAsync(hasSecret: true);
        dialogs.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(false);

        await vm.ResetSecretCommand.ExecuteAsync(null);

        await api.DidNotReceiveWithAnyArgs().ResetSecretAsync(default);
    }

    [Fact]
    public async Task ResetSecret_WhenTheServerRefuses_ShowsTheError()
    {
        var (vm, api, dialogs, notifications, id) = await OpenDevicesAsync(hasSecret: true);
        dialogs.ConfirmAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool>()).Returns(true);
        api.ResetSecretAsync(id, Arg.Any<CancellationToken>()).Returns(ApiResult<DeviceDto>.Fail(ErrorCodes.Forbidden, "Not allowed."));

        await vm.ResetSecretCommand.ExecuteAsync(null);

        notifications.Received(1).Error("Not allowed.", Arg.Any<string?>());
        notifications.DidNotReceive().Success(Arg.Any<string>());
    }

    [Fact]
    public async Task ResetSecret_IsOnlyAvailableWithATerminalSelected()
    {
        var (vm, _, _, _, _) = await OpenDevicesAsync(hasSecret: false);

        vm.SelectedDevice = null;

        vm.ResetSecretCommand.CanExecute(null).Should().BeFalse();
        vm.SelectedDevice = vm.Devices[0];
        vm.ResetSecretCommand.CanExecute(null).Should().BeTrue();
    }

    private LoginViewModel Login()
    {
        _systemApi.GetInfoAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(ApiResult<SystemInfoDto>.Ok(new SystemInfoDto { RestaurantName = "Hotel" }));
        var vm = new LoginViewModel(_authApi, _systemApi, new AuthSession(_store), _settings, Substitute.For<IUserPreferences>(), _navigator, _store)
        {
            Username = "waiter1",
            Password = "secret",
        };
        return vm;
    }

    private static async Task<(DevicesViewModel Vm, IDevicesApi Api, IDialogService Dialogs, INotificationService Notifications, Guid Id)> OpenDevicesAsync(bool hasSecret)
    {
        var api = Substitute.For<IDevicesApi>();
        var dialogs = Substitute.For<IDialogService>();
        var notifications = Substitute.For<INotificationService>();
        var id = Guid.NewGuid();
        api.ListAsync(Arg.Any<CancellationToken>()).Returns(ApiResult<List<DeviceDto>>.Ok(new List<DeviceDto>
        {
            new() { Id = id, Name = "Register 1", IsActive = true, HasSecret = hasSecret, RegisteredAtUtc = DateTime.UtcNow.AddDays(-3) },
        }));
        var menu = Substitute.For<IMenuApi>();
        menu.GetStationsAsync(false, Arg.Any<CancellationToken>()).Returns(ApiResult<List<StationDto>>.Ok(new List<StationDto>()));
        var vm = new DevicesViewModel(api, menu, dialogs, notifications, Substitute.For<IRealtimeClient>(), new ImmediateDispatcher());
        await vm.OnNavigatedToAsync(null);
        vm.SelectedDevice = vm.Devices[0];
        return (vm, api, dialogs, notifications, id);
    }
}
