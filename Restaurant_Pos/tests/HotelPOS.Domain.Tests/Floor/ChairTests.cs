using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Tests.Floor;

// Phase 4 Task 1: a chair can be paid-but-still-seated and then cleaned before it is free again (BD-01, FLR-004).
public class ChairTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private static Chair NewChair() => new(tableId: 1, number: 3);

    [Fact]
    public void Chair_FreeToOccupiedToPaidSeatedToCleaningToFree()
    {
        var chair = NewChair();
        chair.Status.Should().Be(ChairStatus.Free);
        chair.IsActive.Should().BeTrue("a new chair is a real, usable seat");

        chair.Occupy();
        chair.Status.Should().Be(ChairStatus.Occupied);

        chair.MarkPaidSeated();
        chair.Status.Should().Be(ChairStatus.PaidSeated);
        chair.IsInUse.Should().BeTrue("the guest is still sitting there");

        chair.MarkCleaning();
        chair.Status.Should().Be(ChairStatus.Cleaning);
        chair.IsInUse.Should().BeFalse();

        chair.MarkClean();
        chair.Status.Should().Be(ChairStatus.Free);
    }

    [Fact]
    public void Chair_AwaitingBillCanBecomePaidSeated()
    {
        var chair = NewChair();
        chair.Occupy();
        chair.MarkAwaitingBill();

        chair.MarkPaidSeated();

        chair.Status.Should().Be(ChairStatus.PaidSeated);
    }

    [Theory]
    [InlineData(ChairStatus.PaidSeated)]
    [InlineData(ChairStatus.Cleaning)]
    public void Chair_OccupyRefusesPaidSeatedAndCleaning(ChairStatus status)
    {
        var chair = NewChair();
        chair.Occupy();
        chair.MarkPaidSeated();
        if (status == ChairStatus.Cleaning)
        {
            chair.MarkCleaning();
        }

        var act = () => chair.Occupy();

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.ConcurrencyConflict);
        chair.Status.Should().Be(status);
    }

    // Reopening a requested bill puts the group back to ordering: its awaiting-bill chairs are occupied again.
    [Fact]
    public void Chair_AwaitingBillReturnsToOccupied_WhenTheBillIsReopened()
    {
        var chair = NewChair();
        chair.Occupy();
        chair.MarkAwaitingBill();

        chair.ReturnToOccupied();

        chair.Status.Should().Be(ChairStatus.Occupied);
    }

    [Theory]
    [InlineData(ChairStatus.Free)]
    [InlineData(ChairStatus.PaidSeated)]
    [InlineData(ChairStatus.Cleaning)]
    public void Chair_ReturnToOccupied_RefusesAChairThatWasNotAwaitingTheBill(ChairStatus status)
    {
        var chair = NewChair();
        if (status == ChairStatus.PaidSeated)
        {
            chair.Occupy();
            chair.MarkPaidSeated();
        }
        else if (status == ChairStatus.Cleaning)
        {
            chair.MarkCleaning();
        }

        var act = () => chair.ReturnToOccupied();

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void Chair_MarkPaidSeatedRefusesAFreeChair()
    {
        var act = () => NewChair().MarkPaidSeated();

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void Chair_MarkCleanRefusesAChairThatIsNotCleaning()
    {
        var chair = NewChair();
        chair.Occupy();

        var act = () => chair.MarkClean();

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void Chair_MarkCleaningRefusesAnOccupiedChair()
    {
        var chair = NewChair();
        chair.Occupy();

        var act = () => chair.MarkCleaning();

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void Chair_ReserveRefusesAPaidSeatedChair()
    {
        var chair = NewChair();
        chair.Occupy();
        chair.MarkPaidSeated();

        var act = () => chair.Reserve();

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void ChairAndTableEnums_AppendOnly()
    {
        ((int)ChairStatus.PaidSeated).Should().Be(6);
        ((int)TableStatus.Cleaning).Should().Be(8);
        ((int)ChairReleaseReason.Paid).Should().Be(1);
        ((int)ChairReleaseReason.Departed).Should().Be(2);
        ((int)ChairReleaseReason.Moved).Should().Be(3);
        ((int)ChairReleaseReason.Left).Should().Be(4);
        ((int)ChairReleaseReason.Cancelled).Should().Be(5);
        ((int)ChairReleaseReason.Consolidated).Should().Be(6);
        ((int)ChairReleaseReason.Expired).Should().Be(7);
    }

    [Fact]
    public void OrderChair_Release_RecordsWhenAndWhy()
    {
        var chair = NewChair();
        var link = new OrderChair(orderId: 5, chair, Now);

        link.Release(Now.AddMinutes(30), ChairReleaseReason.Departed);

        link.IsActive.Should().BeFalse();
        link.ReleasedAtUtc.Should().Be(Now.AddMinutes(30));
        link.ReleaseReason.Should().Be(ChairReleaseReason.Departed);
    }

    [Fact]
    public void OrderChair_Release_KeepsTheFirstReasonWhenReleasedTwice()
    {
        var link = new OrderChair(orderId: 5, NewChair(), Now);
        link.Release(Now.AddMinutes(1), ChairReleaseReason.Paid);

        link.Release(Now.AddMinutes(2), ChairReleaseReason.Departed);

        link.ReleaseReason.Should().Be(ChairReleaseReason.Paid);
        link.ReleasedAtUtc.Should().Be(Now.AddMinutes(1));
    }

    [Fact]
    public void OrderChair_Hold_CanBeSetAndCleared()
    {
        var link = new OrderChair(orderId: 5, NewChair(), Now);

        link.SetHold(Now.AddMinutes(20));
        link.HoldExpiresAtUtc.Should().Be(Now.AddMinutes(20));

        link.SetHold(null);
        link.HoldExpiresAtUtc.Should().BeNull();
    }
}
