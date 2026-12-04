using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Cash;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Tests.Cash;

// Phase 19 wave A: shift revisions, adjustments and per-method counts (Phase 10: SHF-004, SHF-007, BD-25, PAY-005).
public class CashShiftPhase10Tests
{
    private static readonly DateTime Now = new(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Day = new(2026, 10, 7);

    [Fact]
    public void Reopen_CountsTheRevision_AndDropsTheClosingSnapshot_ButTheRevisionRowKeepsIt()
    {
        var shift = OpenShift();
        shift.Close(new[] { Note(500m, 1) }, 1000m, "Short", 9, 3, Now);
        shift.SetClosingSnapshot("{\"z\":1}");
        shift.ReopenCount.Should().Be(0);
        var revision = new CashShiftRevision(shift.Id, shift.ReopenCount + 1, shift.ClosingSnapshotJson!, "Counted wrong", 9, Now);

        shift.Reopen();

        shift.ReopenCount.Should().Be(1);
        shift.ClosingSnapshotJson.Should().BeNull("the Z report is rebuilt at the next close");
        revision.Revision.Should().Be(1);
        revision.SnapshotJson.Should().Be("{\"z\":1}");
        revision.Reason.Should().Be("Counted wrong");
        revision.ApprovedBy.Should().Be(9);
    }

    [Fact]
    public void ReopenTwice_NumbersTheNextRevisionThree()
    {
        var shift = OpenShift();
        for (var i = 1; i <= 2; i++)
        {
            shift.Close(new[] { Note(500m, 2) }, 1000m, null, null, 3, Now);
            shift.Reopen();
            shift.ReopenCount.Should().Be(i);
        }

        shift.Close(new[] { Note(500m, 2) }, 1000m, null, null, 3, Now);
        (shift.ReopenCount + 1).Should().Be(3, "the third close is revision 3");
    }

    [Fact]
    public void ForceClosedShift_CanBeReopened_AndAFailedReopenDoesNotCount()
    {
        var shift = OpenShift();
        shift.ForceClose(new[] { Note(500m, 1) }, 1000m, "Cashier ill", 9, Now);
        shift.Reopen();
        shift.Status.Should().Be(CashShiftStatus.Open);
        shift.ForcedReason.Should().BeNull();

        shift.Invoking(s => s.Reopen()).Should().Throw<DomainException>().Where(e => e.Code == ErrorCodes.InvalidStateTransition);
        shift.ReopenCount.Should().Be(1);
    }

    [Fact]
    public void ACountWithAVariance_NeedsAReason_AndAShortageIsNegative()
    {
        var shift = OpenShift();

        shift.Invoking(s => s.Close(new[] { Note(500m, 1) }, 1000m, null, null, 3, Now))
            .Should().Throw<DomainException>().WithMessage("*short by 500.00*");

        shift.Close(new[] { Note(500m, 3) }, 1000m, "Tip jar mixed in", 9, 3, Now);
        shift.Variance.Should().Be(500m);
        CashShift.VarianceOf(new[] { Note(500m, 3) }, 1000m).Should().Be(500m);
    }

    [Fact]
    public void Adjustment_AndItsReversal_SumToTheVarianceOfTheCurrentCount()
    {
        // BD-25: a reopen posts the opposite amount, so the sum of a shift's adjustments is the variance of its current count.
        var first = new CashAdjustment(12, -200m, "Shortage at close", 9, Now);
        var reversal = new CashAdjustment(12, 200m, "Reopened", 9, Now.AddHours(1));
        var second = new CashAdjustment(12, -50m, "Shortage at second close", 9, Now.AddHours(2));

        new[] { first, reversal, second }.Sum(a => a.Amount).Should().Be(-50m);
        first.ShiftId.Should().Be(12);
        first.Reason.Should().Be("Shortage at close");
        first.ApprovedBy.Should().Be(9);
        first.At.Should().Be(Now);
    }

    [Theory]
    [InlineData(1000, 1000, 0)]
    [InlineData(1000, 940, -60)]
    [InlineData(1000, 1010.5, 10.5)]
    public void MethodCount_VarianceIsCountedMinusExpected(double expected, double counted, double variance)
    {
        new CashShiftMethodCount(1, 2, (decimal)expected, (decimal)counted).Variance.Should().Be((decimal)variance);
    }

    [Fact]
    public void NonCashReconciliation_RecordsVarianceOnlyForTheMethodsThatWereCounted()
    {
        var shift = OpenShift();

        shift.RecordNonCashReconciliation(upiReconciled: 900m, netUpi: 1000m, cardReconciled: null, netCard: 400m);

        shift.UpiVariance.Should().Be(-100m);
        shift.CardReconciledAmount.Should().BeNull();
        shift.CardVariance.Should().BeNull("a method nobody counted has no variance");
    }

    private static CashShift OpenShift() =>
        new(Guid.NewGuid(), Day, cashierUserId: 3, new[] { Note(500m, 2) }, blindCount: false, openedBy: 3, Now) { Id = 12 };

    private static DenominationCount Note(decimal value, int quantity) => new(1, value, quantity);
}
