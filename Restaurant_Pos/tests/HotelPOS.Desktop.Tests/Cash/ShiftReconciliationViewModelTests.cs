using FluentAssertions;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Enums;
using HotelPOS.Desktop.Modules.Cash;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;
using Xunit;

namespace HotelPOS.Desktop.Tests.Cash;

public sealed class ShiftReconciliationViewModelTests
{
    [Fact]
    public async Task ShiftsViewModel_And_ShiftReportPanel_ExposeCashUpiCardTotalsAndVariances()
    {
        var shift = new CashShiftDto
        {
            Id = 7,
            DeviceName = "Counter 1",
            CashierName = "Priya",
            Status = CashShiftStatus.Closed,
            OpenedAtUtc = DateTime.UtcNow.AddHours(-4),
            ClosedAtUtc = DateTime.UtcNow,
            FloatAmount = 500m,
            ExpectedCash = 1500m,
            CountedCash = 1500m,
            Variance = 0m,
            CashCollections = 1000m,
            NetCash = 1000m,
            UpiCollections = 800m,
            UpiRefunds = 50m,
            NetUpi = 750m,
            CardCollections = 450m,
            NetCard = 450m,
            TotalCollections = 2250m,
            TotalRefunds = 50m,
            NetTotalCollections = 2200m,
            UpiReconciledAmount = 750m,
            UpiVariance = 0m,
            CardReconciledAmount = 440m,
            CardVariance = -10m,
        };

        var cashApi = Substitute.For<ICashApi>();
        cashApi.GetShiftsAsync(null, Arg.Any<CancellationToken>())
            .Returns(ApiResult<List<CashShiftDto>>.Ok(new List<CashShiftDto> { shift }));

        var printing = new ShiftReportPrinting(
            Substitute.For<IPrinterProfiles>(),
            Substitute.For<IDocumentPrinter>(),
            Substitute.For<HotelPOS.Desktop.Services.Navigation.INavigationService>(),
            Substitute.For<INotificationService>());

        var vm = new ShiftsViewModel(
            cashApi,
            Substitute.For<IBillingApi>(),
            Substitute.For<IRealtimeClient>(),
            Substitute.For<IDialogService>(),
            Substitute.For<INotificationService>(),
            printing);

        await vm.RefreshAsync();

        vm.Shifts.Should().ContainSingle();
        vm.Shifts[0].CashNetText.Should().Contain("₹1,000.00");
        vm.Shifts[0].UpiNetText.Should().Contain("₹750.00");
        vm.Shifts[0].CardNetText.Should().Contain("₹450.00");
        vm.Shifts[0].TotalNetText.Should().Contain("₹2,200.00");
        vm.TotalUpiNetText.Should().Contain("₹750.00");
        vm.TotalCardNetText.Should().Contain("₹450.00");

        var report = new ShiftReportDto
        {
            Shift = shift,
            IsFinal = true,
            FloatAmount = 500m,
            CashSales = 1000m,
            ExpectedCash = 1500m,
            CountedCash = 1500m,
            Variance = 0m,
            TotalCollections = 2250m,
            TotalRefunds = 50m,
            NetCollections = 2200m,
            UpiReconciledAmount = 750m,
            UpiVariance = 0m,
            CardReconciledAmount = 440m,
            CardVariance = -10m,
            Payments = new[]
            {
                new ShiftPaymentRowDto { Method = "Cash", MethodCode = "CASH", IsCash = true, Payments = 2, Amount = 1000m, Net = 1000m },
                new ShiftPaymentRowDto { Method = "UPI", MethodCode = "UPI", Payments = 3, Amount = 800m, Refunds = 1, RefundAmount = 50m, Net = 750m },
                new ShiftPaymentRowDto { Method = "Card", MethodCode = "CARD", Payments = 1, Amount = 450m, Net = 450m },
            },
        };

        var panel = new ShiftReportPanelViewModel(report, printing, "shifts", () => { });
        panel.Reconciliation.Should().Contain(l => l.Label == "UPI POS net" && l.Value.Contains("₹750.00"));
        panel.Reconciliation.Should().Contain(l => l.Label == "Card variance" && l.Value.Contains("₹10.00"));

        var printed = ShiftReportLayout.Lines(report, 48, "Rs.").Select(l => l.Text).ToList();
        printed.Should().Contain("NON-CASH RECONCILIATION");
        printed.Should().Contain(l => l.Contains("UPI POS net", StringComparison.Ordinal));
        printed.Should().Contain(l => l.Contains("Card variance", StringComparison.Ordinal));
    }
}
