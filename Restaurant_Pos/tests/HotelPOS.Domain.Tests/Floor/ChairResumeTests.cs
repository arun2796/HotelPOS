using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Domain.Tests.Floor;

// Phase 6 Task 4: a paid party that orders more (supplemental order) keeps its seats; the chair goes back to Occupied.
public class ChairResumeTests
{
    private static Chair NewChair() => new(tableId: 1, number: 2);

    [Theory]
    [InlineData(ChairStatus.PaidSeated)]
    [InlineData(ChairStatus.Occupied)]
    public void ResumeOrdering_TakesAPaidSeatedChairBackToOccupied(ChairStatus from)
    {
        var chair = NewChair();
        chair.Occupy();
        if (from == ChairStatus.PaidSeated)
        {
            chair.MarkPaidSeated();
        }

        chair.ResumeOrdering();

        chair.Status.Should().Be(ChairStatus.Occupied);
    }

    [Theory]
    [InlineData(ChairStatus.Free)]
    [InlineData(ChairStatus.Cleaning)]
    [InlineData(ChairStatus.AwaitingBill)]
    public void ResumeOrdering_RefusesAChairNobodyPaidSittingAt(ChairStatus from)
    {
        var chair = NewChair();
        switch (from)
        {
            case ChairStatus.AwaitingBill:
                chair.Occupy();
                chair.MarkAwaitingBill();
                break;
            case ChairStatus.Cleaning:
                chair.Occupy();
                chair.MarkPaidSeated();
                chair.MarkCleaning();
                break;
        }

        var act = () => chair.ResumeOrdering();

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }
}
