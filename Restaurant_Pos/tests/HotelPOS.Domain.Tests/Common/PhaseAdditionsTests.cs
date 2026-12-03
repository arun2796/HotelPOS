using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Contracts.Print;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Identity;
using HotelPOS.Domain.Printing;

namespace HotelPOS.Domain.Tests.Common;

// Phase 19 wave A: small domain additions of Phases 8, 12, 13 and 18 that had no test (BD-24, SEC-001, PRN-001/002, UIX-012).
public class BusinessTimeZoneTests
{
    [Theory]
    [InlineData("Asia/Kolkata")]
    [InlineData("India Standard Time")]
    public void BothIanaAndWindowsIds_ResolveToIndiaTime(string id)
    {
        BusinessTimeZone.TryFind(id, out var zone).Should().BeTrue();

        zone.GetUtcOffset(new DateTime(2026, 10, 7, 0, 0, 0, DateTimeKind.Utc)).Should().Be(TimeSpan.FromHours(5.5));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Mars/Olympus")]
    public void AnEmptyOrUnknownId_FallsBackToTheServerZone(string? id)
    {
        BusinessTimeZone.TryFind(id, out var zone).Should().BeFalse();

        zone.Should().Be(TimeZoneInfo.Local);
        BusinessTimeZone.Resolve(id).Should().Be(TimeZoneInfo.Local);
    }

    [Fact]
    public void TheDefaultId_Resolves()
    {
        BusinessTimeZone.TryFind(BusinessTimeZone.DefaultId, out _).Should().BeTrue();
    }
}

public class DeviceSecretTests
{
    private static readonly DateTime Now = new(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ANewDevice_HasNoSecret_UntilEnrolled_AndAResetClearsIt()
    {
        var device = new Device(Guid.NewGuid(), "Counter 1", DeviceType.Billing, Now);
        device.HasSecret.Should().BeFalse();

        device.SetSecretHash(new string('a', 64), Now);

        device.HasSecret.Should().BeTrue();
        device.SecretHash.Should().Be(new string('a', 64));
        device.SecretIssuedAt.Should().Be(Now);

        device.ClearSecret();

        device.HasSecret.Should().BeFalse();
        device.SecretHash.Should().BeNull();
        device.SecretIssuedAt.Should().BeNull();
    }
}

public class PrintLogFlagsTests
{
    private static readonly DateTime At = new(2026, 10, 14, 6, 30, 0, DateTimeKind.Utc);

    [Fact]
    public void WithoutAFlag_TheCopyNumberDecidesWhetherItIsTheOriginal_AsBeforePhase8()
    {
        Entry(copy: 1).IsOriginal.Should().BeTrue();
        Entry(copy: 1).CopyLabel.Should().BeNull();
        Entry(copy: 2).IsOriginal.Should().BeFalse();
        Entry(copy: 2).CopyLabel.Should().Be(TemplateLimits.DuplicateLabel);
    }

    [Fact]
    public void TheServersFlagWins_SoAFailedFirstSendNeverTurnsTheRealFirstCopyIntoADuplicate()
    {
        var secondCopyButOriginal = Entry(copy: 2, isOriginal: true);
        var firstCopyButNotOriginal = Entry(copy: 1, isOriginal: false);

        secondCopyButOriginal.IsOriginal.Should().BeTrue();
        secondCopyButOriginal.CopyLabel.Should().BeNull();
        firstCopyButNotOriginal.IsOriginal.Should().BeFalse();
        firstCopyButNotOriginal.CopyLabel.Should().Be(TemplateLimits.DuplicateLabel);
    }

    [Fact]
    public void KitchenDocuments_SayReprintNotANewOrder_InsteadOfDuplicate()
    {
        var kot = new PrintLogEntry(PrintDocumentType.Kot, 5, 2, PrintOutput.Printer, "Kitchen", null, 1, At, null, isOriginal: false, isAutoPrint: false, reprintReason: "  Slip torn ");
        var amend = new PrintLogEntry(PrintDocumentType.KotAmendment, 5, 1, PrintOutput.Printer, "Kitchen", null, 1, At, null);
        var receipt = Entry(copy: 2);

        kot.IsKitchenDocument.Should().BeTrue();
        kot.KitchenCopyLabel.Should().Be(TemplateLimits.KotReprintLabel);
        kot.ReprintReason.Should().Be("Slip torn");
        amend.IsKitchenDocument.Should().BeTrue();
        amend.KitchenCopyLabel.Should().BeNull("a first copy carries no label");
        receipt.IsKitchenDocument.Should().BeFalse();
    }

    [Fact]
    public void AutoPrintClaim_AndABlankReason_AreStoredAsGiven()
    {
        var auto = new PrintLogEntry(PrintDocumentType.Kot, 5, 1, PrintOutput.Printer, "Kitchen", null, null, At, Guid.NewGuid(), isAutoPrint: true, reprintReason: "  ");

        auto.IsAutoPrint.Should().BeTrue();
        auto.ReprintReason.Should().BeNull();
        auto.Result.Should().Be(PrintResult.Reserved, "a printer copy waits for the terminal's answer");
    }

    private static PrintLogEntry Entry(int copy, bool? isOriginal = null) =>
        new(PrintDocumentType.Receipt, 9, copy, PrintOutput.Printer, "Counter", null, 1, At, null, isOriginal);
}

public class StatusStatesTests
{
    public static TheoryData<StatusState> AllStates()
    {
        var data = new TheoryData<StatusState>();
        foreach (var state in Enum.GetValues<StatusState>())
        {
            data.Add(state);
        }

        return data;
    }

    [Fact]
    public void ThereAreTwelveStates()
    {
        Enum.GetValues<StatusState>().Should().HaveCount(12);
    }

    [Theory]
    [MemberData(nameof(AllStates))]
    public void EveryState_HasALabelAnIconAndATokenSlug_SoColourIsNeverTheOnlySignal(StatusState state)
    {
        var display = StatusStates.Display(state);

        display.Label.Should().NotBeNullOrWhiteSpace();
        display.Icon.Should().NotBeNullOrWhiteSpace();
        StatusStates.Slug(state).Should().MatchRegex("^[a-z]+(-[a-z]+)*$");
        StatusStates.Resolve(state)!.Value.State.Should().Be(state);
    }

    [Fact]
    public void TheSlugsAreUnique_AndOutOfServiceKeepsItsOlderName()
    {
        Enum.GetValues<StatusState>().Select(StatusStates.Slug).Should().OnlyHaveUniqueItems();
        StatusStates.Slug(StatusState.OutOfService).Should().Be("out");
        StatusStates.Slug(StatusState.PaymentPending).Should().Be("payment-pending");
    }

    [Fact]
    public void EveryTableOrderTicketChairPaymentBillAndReservationStatus_HasADisplay_AndDraftOrCancelledHaveNoSemanticState()
    {
        foreach (var s in Enum.GetValues<TableStatus>()) StatusStates.Resolve(s).Should().NotBeNull(s.ToString());
        foreach (var s in Enum.GetValues<ChairStatus>()) StatusStates.Resolve(s).Should().NotBeNull(s.ToString());
        foreach (var s in Enum.GetValues<OrderStatus>()) StatusStates.Resolve(s).Should().NotBeNull(s.ToString());
        foreach (var s in Enum.GetValues<KitchenOrderStatus>()) StatusStates.Resolve(s).Should().NotBeNull(s.ToString());
        foreach (var s in Enum.GetValues<PaymentStatus>()) StatusStates.Resolve(s).Should().NotBeNull(s.ToString());
        foreach (var s in Enum.GetValues<BillStatus>()) StatusStates.Resolve(s).Should().NotBeNull(s.ToString());
        foreach (var s in Enum.GetValues<ReservationStatus>()) StatusStates.Resolve(s).Should().NotBeNull(s.ToString(), "AutoReleased once had no wording");

        StatusStates.Of(OrderStatus.Draft).Should().BeNull();
        StatusStates.Of(OrderStatus.Cancelled).Should().BeNull();
        StatusStates.Of(KitchenOrderStatus.Cancelled).Should().BeNull();
    }

    [Theory]
    [InlineData(TableStatus.Available, StatusState.Available)]
    [InlineData(TableStatus.Ordering, StatusState.Occupied)]
    [InlineData(TableStatus.Billing, StatusState.PaymentPending)]
    [InlineData(TableStatus.Cleaning, StatusState.Cleaning)]
    [InlineData(TableStatus.OutOfService, StatusState.OutOfService)]
    public void TableStatuses_MapToTheirFamily(TableStatus table, StatusState expected)
    {
        StatusStates.Of(table).Should().Be(expected);
    }

    [Theory]
    [InlineData(ChairStatus.Free, StatusState.Available)]
    [InlineData(ChairStatus.AwaitingBill, StatusState.PaymentPending)]
    [InlineData(ChairStatus.PaidSeated, StatusState.Completed)]
    [InlineData(ChairStatus.Reserved, StatusState.Reserved)]
    public void ChairStatuses_MapToTheirFamily(ChairStatus chair, StatusState expected)
    {
        StatusStates.Of(chair).Should().Be(expected);
    }

    [Fact]
    public void AnUnknownTypeResolvesToNull_AndTheOfflineChipIsTheOfflineState()
    {
        StatusStates.Resolve("nonsense").Should().BeNull();
        StatusStates.Of(StatusPresentation.Offline).Should().Be(StatusState.Offline);
    }
}
