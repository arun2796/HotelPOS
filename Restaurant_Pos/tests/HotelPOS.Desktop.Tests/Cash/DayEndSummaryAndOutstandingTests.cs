using System.Globalization;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Reports;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Cash;
using HotelPOS.Desktop.Modules.Reports;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Cash;

// Phase 19 wave B: the Day End summary cards added in Phases 10/18 (sales, collections bridge, adjustments, exceptions), the Outstanding screen and the
// per-method (other than cash) reconciliation boxes of the shift count panel.
public sealed class DayEndSummaryAndOutstandingTests
{
    private readonly ICashApi _cash = Substitute.For<ICashApi>();
    private readonly INavigationService _navigation = Substitute.For<INavigationService>();

    [Fact]
    public async Task TheSummaryStep_SplitsSalesBridgeAdjustmentsAndExceptions_IntoTheirOwnCards()
    {
        var wizard = await OpenAsync(new DayEndSummaryDto
        {
            Bills = 40,
            GrossSales = 50_000m,
            Refunds = 500m,
            NetSales = 49_500m,
            CashVariance = -150m,
            CashAdjustmentsTotal = -150m,
            Adjustments = new[] { new DayEndAdjustmentRowDto { ShiftId = 3, CashierName = "Priya", Amount = -150m, Reason = "short at close", AtUtc = DateTime.UtcNow } },
            Shifts = new[]
            {
                new DayEndShiftRowDto { ShiftId = 3, DeviceName = "BILLING-01", CashierName = "Priya", Status = CashShiftStatus.Closed, Variance = -150m },
                new DayEndShiftRowDto { ShiftId = 4, DeviceName = "BILLING-02", CashierName = "Ravi", Status = CashShiftStatus.Closed, Variance = 20m },
                new DayEndShiftRowDto { ShiftId = 5, DeviceName = "BILLING-03", CashierName = "Asha", Status = CashShiftStatus.Closed, Variance = 0m },
            },
            Reconciliation = new DayEndReconciliationDto
            {
                CollectedOnTodaysInvoices = 45_000m,
                CollectedOnEarlierInvoices = 3_000m,
                RefundsToday = 500m,
                NetCollections = 47_500m,
                UnpaidOnTodaysInvoices = 5_000m,
                OutsideAnyShiftNet = 800m,
                ShiftsNetOutsideWindow = 100m,
            },
        });

        wizard.SalesLines.Select(l => l.Label).Should().Contain(new[] { "Gross sales", "Net sales" }).And.NotContain(l => l.StartsWith("Collected", StringComparison.Ordinal));

        wizard.HasBridge.Should().BeTrue();
        wizard.BridgeSection.Select(l => l.Label).Should().Equal(
            "Collected on today's invoices", "Collected on earlier invoices", "Refunds returned today", "Net collections", "Unpaid on today's invoices");
        wizard.BridgeSection.Single(l => l.Label == "Refunds returned today").Value.Should().Be(Money.Format(-500m), "refunds are shown as money going out");
        wizard.BridgeSection.Single(l => l.Label == "Net collections").IsTotal.Should().BeTrue();

        wizard.HasAdjustments.Should().BeTrue();
        wizard.AdjustmentLines.Should().ContainSingle().Which.Label.Should().Contain("Priya").And.Contain("short at close");
        wizard.AdjustmentLines[0].Value.Should().Be(Money.Format(-150m));
        wizard.AdjustmentTotalText.Should().Be(Money.Format(-150m));

        wizard.HasExceptions.Should().BeTrue();
        wizard.ExceptionLines.Select(l => l.Label).Should().Equal(
            "Payments taken without a shift (manager exception)",
            "Shift payments taken after the day's cut-off",
            "Priya · BILLING-01 closed short",
            "Ravi · BILLING-02 closed over");
        wizard.ExceptionLines.Last().Value.Should().Be(Money.Format(20m), "an over or short close is shown as a magnitude");
        wizard.ExceptionLines.Should().NotContain(l => l.Label.Contains("Asha"), "a shift that balanced is not an exception");

        // The old combined list still holds sales + bridge (and the shortage posting) for anything that reads it.
        wizard.Totals.Select(l => l.Label).Should().Contain("Cash shortage (-) / excess (+) posted").And.Contain("Net collections");
    }

    [Fact]
    public async Task NoShiftPayments_FromTheSummaryExceptions_AreListedOnePerPayment_WithWhoApprovedThem()
    {
        var wizard = await OpenAsync(new DayEndSummaryDto
        {
            Bills = 5,
            NetSales = 2_000m,
            Exceptions = new[]
            {
                new DayEndExceptionRowDto { PaymentId = 11, BillId = 7, BillLabel = "T05", Method = "Cash", Amount = 800m, CashierName = "Priya", ApprovedByName = "Manager Mani", AtUtc = DateTime.UtcNow },
                new DayEndExceptionRowDto { PaymentId = 12, BillId = 8, BillLabel = "INV-8", Method = "UPI", Amount = -150m, CashierName = "Ravi", ApprovedByName = null, AtUtc = DateTime.UtcNow },
            },
        });

        wizard.HasExceptions.Should().BeTrue("a day with no-shift payments has something to look at even without a reconciliation block");
        wizard.ExceptionLines.Should().HaveCount(2);
        wizard.ExceptionLines[0].Label.Should().Contain("T05").And.Contain("Cash").And.Contain("Priya").And.Contain("Manager Mani");
        wizard.ExceptionLines[0].Value.Should().Be(Money.Format(800m));
        wizard.ExceptionLines[1].Label.Should().Contain("INV-8").And.Contain("UPI").And.Contain("Ravi");
        wizard.ExceptionLines[1].Value.Should().Be(Money.Format(-150m), "money returned with no shift keeps its sign");
    }

    [Fact]
    public async Task ACleanDay_HasNoExceptionsAdjustmentsOrZeroLines()
    {
        var wizard = await OpenAsync(new DayEndSummaryDto
        {
            Bills = 10,
            NetSales = 9_000m,
            Reconciliation = new DayEndReconciliationDto { CollectedOnTodaysInvoices = 9_000m, NetCollections = 9_000m },
        });

        wizard.HasExceptions.Should().BeFalse();
        wizard.HasAdjustments.Should().BeFalse();
        wizard.HasBridge.Should().BeTrue();
        wizard.BridgeSection.Select(l => l.Label).Should().NotContain(new[] { "Collected on later invoices", "Payment reversals today", "Collected on bills not yet invoiced" },
            "lines that are zero are left out");
    }

    [Fact]
    public async Task ASnapshotFromBeforePhase18_HasNoBridge_AndStillShowsItsSales()
    {
        var wizard = await OpenAsync(new DayEndSummaryDto { Bills = 10, GrossSales = 9_000m, NetSales = 9_000m });

        wizard.HasBridge.Should().BeFalse("the old snapshot has no Reconciliation block");
        wizard.BridgeSection.Should().BeEmpty();
        wizard.SalesLines.Should().NotBeEmpty();
        wizard.HasExceptions.Should().BeFalse();
    }

    [Fact]
    public async Task OpenOutstanding_GoesToTheOutstandingScreen()
    {
        var wizard = await OpenAsync(new DayEndSummaryDto());

        await wizard.OpenOutstandingCommand.ExecuteAsync(null);

        await _navigation.Received(1).NavigateToPageAsync<OutstandingViewModel>(Arg.Any<object?>());
    }

    [Fact]
    public async Task Outstanding_ListsTheOldestBalanceFirst_WithAgeTotalAndSearch()
    {
        var reports = Substitute.For<IReportsApi>();
        reports.GetRowsAsync<OutstandingBillRowDto>(ReportKeys.Outstanding, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<List<OutstandingBillRowDto>>.Ok(new List<OutstandingBillRowDto>
            {
                Row(1, "INV-1", "T05", "Priya", total: 1000m, paid: 400m, ageHours: 0.5m),
                Row(2, "INV-2", "T07", "Ravi", total: 700m, paid: 0m, ageHours: 30m),
                Row(3, null, "", "Asha", total: 300m, paid: 0m, ageHours: 100m),
            }));
        var vm = new OutstandingViewModel(reports, _navigation);

        await vm.OnNavigatedToAsync(null);

        vm.Rows.Select(r => r.Row.BillNumber).Should().Equal(3, 2, 1);
        vm.TotalText.Should().Be(HotelPOS.Desktop.Modules.Common.Rupees.Format(600m + 700m + 300m));
        vm.CountText.Should().Be("3 bills");
        vm.OldestText.Should().Be("4 days");
        vm.Summary.Should().Be($"3 bills · {HotelPOS.Desktop.Modules.Common.Rupees.Format(1600m)} owed · oldest 4 days");
        vm.Rows[0].PlaceText.Should().Be("Counter", "a bill with no table is a counter sale");
        vm.Rows[0].BillText.Should().Be("#3");
        vm.Rows[1].BillText.Should().Be("INV-2 · #2");
        vm.Rows[1].AgeText.Should().Be("30 h");
        vm.Rows[2].AgeText.Should().Be("under an hour");
        vm.Rows.Select(r => r.IsOld).Should().Equal(true, true, false);
        vm.Rows[0].AgeKey.Should().BeGreaterThan(vm.Rows[1].AgeKey, "the age column sorts on hours, not on the words");

        vm.SearchText = "ravi";
        vm.Rows.Select(r => r.Row.BillNumber).Should().Equal(2);
        vm.Summary.Should().Be($"1 bill · {HotelPOS.Desktop.Modules.Common.Rupees.Format(700m)} owed · oldest 30 h");
    }

    [Fact]
    public async Task Outstanding_WithNothingOwed_SaysSo_AndAWrongDateRangeIsRefused()
    {
        var reports = Substitute.For<IReportsApi>();
        reports.GetRowsAsync<OutstandingBillRowDto>(ReportKeys.Outstanding, Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<List<OutstandingBillRowDto>>.Ok(new List<OutstandingBillRowDto>()));
        var vm = new OutstandingViewModel(reports, _navigation);

        await vm.OnNavigatedToAsync(null);
        vm.Summary.Should().Be("Nothing is owed.");
        vm.OldestText.Should().Be("—");

        reports.ClearReceivedCalls();
        vm.From = new DateTime(2026, 12, 10);
        vm.To = new DateTime(2026, 12, 1);
        await vm.LoadCommand.ExecuteAsync(null);
        vm.ErrorMessage.Should().Contain("before the start");
        await reports.DidNotReceiveWithAnyArgs().GetRowsAsync<OutstandingBillRowDto>(default!, default, default);
    }

    [Fact]
    public void TheCountPanel_ReconcilesEveryOtherMethod_NotOnlyUpiAndCard()
    {
        var panel = CountPanel();

        panel.SetReport(new ShiftReportDto
        {
            Payments = new[]
            {
                new ShiftPaymentRowDto { PaymentMethodId = 1, Method = "Cash", MethodCode = "CASH", IsCash = true, Net = 1000m },
                new ShiftPaymentRowDto { PaymentMethodId = 2, Method = "UPI", MethodCode = "UPI", Net = 500m },
                new ShiftPaymentRowDto { PaymentMethodId = 3, Method = "Card", MethodCode = "CARD", Net = 700m },
                new ShiftPaymentRowDto { PaymentMethodId = 4, Method = "Wallet", MethodCode = "WALLET", Net = 250m },
                new ShiftPaymentRowDto { PaymentMethodId = 5, Method = "Room charge", MethodCode = "ROOM", Net = 90m },
            },
            Warnings = new[] { new ShiftWarningDto { BillId = 9, Kind = "OpenBill", Message = "Bill 9 is still open on this terminal." } },
        });

        panel.HasOtherMethods.Should().BeTrue();
        panel.OtherMethods.Select(m => m.Method).Should().Equal("Wallet", "Room charge");
        panel.OtherMethods.Select(m => m.Expected).Should().Equal(250m, 90m);
        panel.HasWarnings.Should().BeTrue();
        panel.Warnings.Should().Equal("Bill 9 is still open on this terminal.");

        panel.MethodReconciliations.Should().BeEmpty("nothing is sent for a box left blank");
        panel.OtherMethods[0].Input = "240";
        panel.OtherMethods[1].Input = "abc";
        panel.MethodReconciliations.Should().ContainSingle().Which.Should().BeEquivalentTo(new MethodReconciliationDto { PaymentMethodId = 4, Amount = 240m });

        panel.SetReport(new ShiftReportDto());
        panel.HasOtherMethods.Should().BeFalse();
        panel.HasWarnings.Should().BeFalse();
    }

    [Theory]
    [InlineData("1,234.50", 1234.5)]
    [InlineData("₹ 500", 500)]
    [InlineData("12.5", 12.5)]
    [InlineData("0", 0)]
    public void TheCountBoxes_ParseWhatACashierTypes(string typed, double expected)
    {
        var row = new MethodCountRow(4, "Wallet", 100m) { Input = typed };

        row.Amount.Should().Be((decimal)expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-50")]
    public void TheCountBoxes_IgnoreEmptyTextAndNegativeAmounts(string typed)
    {
        new MethodCountRow(4, "Wallet", 100m) { Input = typed }.Amount.Should().BeNull();
    }

    [Fact]
    public void TheUpiAndCardBoxes_ShowShortExcessAndMatched_AsYouType()
    {
        var panel = CountPanel(upiExpected: 2500m, cardExpected: 1000m);

        panel.UpiDiffBadgeText.Should().Be("Pending");
        panel.UpiReconciledInput = "2,000";
        panel.UpiDiffBadgeText.Should().Be("Short ₹500.00");
        panel.CardReconciledInput = "1000.5";
        panel.CardDiffBadgeText.Should().Be("Excess ₹0.50");
        panel.MatchUpiExpectedCommand.Execute(null);
        panel.UpiDiffBadgeText.Should().Be("Matched ₹0.00");
    }

    private async Task<DayEndViewModel> OpenAsync(DayEndSummaryDto summary)
    {
        _cash.GetPrecheckAsync(Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult<DayEndPrecheckDto>.Ok(new DayEndPrecheckDto { BusinessDay = new DateOnly(2026, 12, 2), Summary = summary }));
        var wizard = new DayEndViewModel(_cash, _navigation, Substitute.For<INotificationService>());
        await wizard.OnNavigatedToAsync(null);
        return wizard;
    }

    private static ShiftCountPanelViewModel CountPanel(decimal upiExpected = 0m, decimal cardExpected = 0m)
    {
        var sheet = new DenominationSheetViewModel(
            new List<DenominationDto> { new() { Id = 1, Value = 500m, Label = "₹500", Kind = DenominationKind.Note, SortOrder = 1, IsActive = true } }, expected: 1000m);
        return new ShiftCountPanelViewModel(ShiftCountMode.Close, sheet, "BILLING-01 · Priya", _ => Task.CompletedTask, () => { },
            summary: new ForceCloseSummaryContext(CashBills: 1000m, OpeningFloat: 0m, CashExpected: 1000m, UpiExpected: upiExpected, CardExpected: cardExpected, SettledBillCount: 3));
    }

    private static OutstandingBillRowDto Row(int number, string? invoice, string table, string waiter, decimal total, decimal paid, decimal ageHours) => new()
    {
        BillNumber = number, InvoiceNumber = invoice, TableCode = table, WaiterName = waiter, Status = "Finalized", GrandTotal = total, Paid = paid, Balance = total - paid,
        RequestedAtUtc = DateTime.UtcNow.AddHours((double)-ageHours), AgeHours = ageHours,
    };
}
