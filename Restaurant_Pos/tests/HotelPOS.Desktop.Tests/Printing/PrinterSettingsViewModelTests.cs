using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Modules.Printing;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Tests.Support;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Printing;

// Phase 19 wave B: PRN-008 kitchen printer per station and PRN-006 cash drawer connector, as the Printers screen edits them.
public sealed class PrinterSettingsViewModelTests
{
    private readonly InMemorySettings _settings = new(new ClientSettings { DeviceName = "KITCHEN-01" });
    private readonly INotificationService _notifications = Substitute.For<INotificationService>();
    private readonly IMenuApi _menu = Substitute.For<IMenuApi>();

    public PrinterSettingsViewModelTests()
    {
        _menu.GetStationsAsync(false, Arg.Any<CancellationToken>()).Returns(ApiResult<List<StationDto>>.Ok(new List<StationDto>
        {
            new() { Id = 2, Name = "Bar", SortOrder = 2, IsActive = true },
            new() { Id = 1, Name = "Main kitchen", SortOrder = 1, IsActive = true },
        }));
    }

    [Fact]
    public async Task TheScreen_OffersOneKitchenPrinterPerStation_InStationOrder_AndTheThreeDocumentPrinters()
    {
        var vm = await OpenAsync();

        vm.Profiles.Select(p => p.Type).Should().Equal(PrintDocumentType.Kot, PrintDocumentType.Invoice, PrintDocumentType.Receipt);
        vm.HasStationProfiles.Should().BeTrue();
        vm.StationProfiles.Select(p => p.StationName).Should().Equal("Main kitchen", "Bar");
        vm.StationProfiles.Should().OnlyContain(p => p.IsStationEditor && !p.ShowAutoPrint && p.Type == PrintDocumentType.Kot);
        vm.StationProfiles[0].Title.Should().Be("Kitchen printer · Main kitchen");
        vm.StationProfiles.Should().OnlyContain(p => !p.IsEnabled, "nothing is configured yet");
    }

    [Fact]
    public async Task ASavedStationPrinter_IsShownEnabledAgain()
    {
        _settings.Current.KotPrinters[2] = new PrinterProfile { Kind = PrinterKind.Network, Host = "10.0.0.8", Port = 9100 };
        var current = _settings.Current;
        current.KotPrinters[2] = new PrinterProfile { Kind = PrinterKind.Network, Host = "10.0.0.8", Port = 9100 };
        _settings.Save(current);

        var vm = await OpenAsync();

        var bar = vm.StationProfiles.Single(p => p.StationId == 2);
        bar.IsEnabled.Should().BeTrue();
        bar.Host.Should().Be("10.0.0.8");
        vm.StationProfiles.Single(p => p.StationId == 1).IsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task Save_WritesEachEnabledStationPrinter_AndRemovesTheOnesSwitchedOff()
    {
        var seed = _settings.Current;
        seed.KotPrinters[1] = new PrinterProfile { Kind = PrinterKind.Network, Host = "10.0.0.5", Port = 9100 };
        _settings.Save(seed);
        var vm = await OpenAsync();

        vm.StationProfiles.Single(p => p.StationId == 1).IsEnabled = false;
        var bar = vm.StationProfiles.Single(p => p.StationId == 2);
        bar.IsEnabled = true;
        bar.Kind = PrinterKind.Network;
        bar.Host = " 10.0.0.9 ";
        bar.Port = "9101";
        vm.SaveCommand.Execute(null);

        _settings.Current.KotPrinters.Keys.Should().Equal(2);
        _settings.Current.KotPrinters[2].Host.Should().Be("10.0.0.9");
        _settings.Current.KotPrinters[2].Port.Should().Be(9101);
        _notifications.Received(1).Success(Arg.Is<string>(m => m.Contains("saved")));
    }

    [Fact]
    public async Task Save_RefusesABadStationPrinter_AndSavesNothing()
    {
        var vm = await OpenAsync();
        var bar = vm.StationProfiles.Single(p => p.StationId == 2);
        bar.IsEnabled = true;
        bar.Kind = PrinterKind.Network;
        bar.Host = "10.0.0.9";
        bar.Port = "99999";
        var saves = _settings.SaveCount;

        vm.SaveCommand.Execute(null);

        bar.Error.Should().Contain("port");
        vm.ErrorMessage.Should().Contain("Fix the highlighted printer");
        _settings.SaveCount.Should().Be(saves);
        _settings.Current.KotPrinters.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutTheStationList_TheTerminalsOwnKitchenPrinterStillWorks()
    {
        _menu.GetStationsAsync(false, Arg.Any<CancellationToken>()).Returns(ApiResult<List<StationDto>>.ConnectionFailure("down"));

        var vm = await OpenAsync();

        vm.HasStationProfiles.Should().BeFalse();
        vm.Profiles.Should().HaveCount(3);
    }

    [Fact]
    public void TheCashDrawer_IsAThermalReceiptOrInvoiceOption_WithConnectorOneOrTwo()
    {
        var invoice = new PrinterProfileEditor(PrintDocumentType.Invoice, null, autoPrint: false)
        {
            IsEnabled = true, Kind = PrinterKind.Network, Host = "10.0.0.5", OpenDrawer = true, DrawerPin = 1,
        };
        invoice.ShowsDrawer.Should().BeTrue();
        invoice.ShowDrawerPin.Should().BeTrue();
        var built = invoice.Build(out var error);
        error.Should().BeNull();
        built!.OpenDrawer.Should().BeTrue();
        built.DrawerPin.Should().Be(1);

        // A Windows driver printer cannot pulse the drawer: the option is dropped, not saved.
        invoice.Kind = PrinterKind.Windows;
        invoice.PrinterName = "Office laser";
        invoice.Build(out _)!.OpenDrawer.Should().BeFalse();

        // The kitchen printer has no drawer at all.
        var kot = new PrinterProfileEditor(PrintDocumentType.Kot, null, autoPrint: true)
        {
            IsEnabled = true, Kind = PrinterKind.Network, Host = "10.0.0.5", OpenDrawer = true,
        };
        kot.ShowsDrawer.Should().BeFalse();
        kot.ShowDrawerPin.Should().BeFalse();
        kot.Build(out _)!.OpenDrawer.Should().BeFalse();
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(7, 0)]
    public void TheDrawerConnector_IsNormalisedToZeroOrOne(int stored, int shown)
    {
        var editor = new PrinterProfileEditor(PrintDocumentType.Receipt, new PrinterProfile { Kind = PrinterKind.Network, Host = "h", OpenDrawer = true, DrawerPin = stored }, autoPrint: true);

        editor.DrawerPin.Should().Be(shown);
        editor.OpenDrawer.Should().BeTrue();
    }

    private async Task<PrinterSettingsViewModel> OpenAsync()
    {
        var vm = new PrinterSettingsViewModel(_settings, Substitute.For<IDocumentPrinter>(), Substitute.For<IWindowsPrinterChannel>(), _notifications, menuApi: _menu);
        await vm.OnNavigatedToAsync(null);
        return vm;
    }
}
