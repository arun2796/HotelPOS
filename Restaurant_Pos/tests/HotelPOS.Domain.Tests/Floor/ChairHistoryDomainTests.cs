using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Domain.Tests.Floor;

// Phase 4 Task 8 (FLR-024): taking seats away switches them off, it does not delete them, so what happened on them stays on record.
public class ChairHistoryDomainTests
{
    private static Table NewTable(int capacity = 4) => new("t05", null, sectionId: 1, capacity: capacity);

    [Fact]
    public void Chair_Deactivate_RefusesAChairInUse_AndFreesAReservedOne()
    {
        var sitting = new Chair(1, 3);
        sitting.Occupy();
        var act = () => sitting.Deactivate();
        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        sitting.IsActive.Should().BeTrue();

        var reserved = new Chair(1, 4);
        reserved.Reserve();
        reserved.Deactivate();
        reserved.IsActive.Should().BeFalse();
        reserved.Status.Should().Be(ChairStatus.Free);

        reserved.Reactivate();
        reserved.IsActive.Should().BeTrue();
    }

    [Fact]
    public void ReducingCapacity_SwitchesTheHighSeatsOff_AndGrowingSwitchesTheSameOnesBackOn()
    {
        var table = NewTable(4);
        var seats = table.Chairs.ToList();
        seats.Should().HaveCount(4);

        table.Update("T05", null, 1, 2);

        table.Chairs.Should().HaveCount(4, "nothing is deleted");
        table.Chairs.Where(c => c.IsActive).Select(c => c.Number).Should().Equal(1, 2);
        table.Chairs.Where(c => !c.IsActive).Select(c => c.Number).Should().Equal(3, 4);

        table.Update("T05", null, 1, 5);

        table.Chairs.Should().HaveCount(5, "seats 3 and 4 came back, one new seat was added");
        table.Chairs.Should().OnlyContain(c => c.IsActive);
        foreach (var number in new[] { 3, 4 })
        {
            table.Chairs.Single(c => c.Number == number).Should().BeSameAs(seats.Single(c => c.Number == number));
        }
    }

    [Fact]
    public void ReducingCapacity_IsRefusedWhileAChairIsInUse()
    {
        var table = NewTable(4);
        table.Chairs.Single(c => c.Number == 4).Occupy();

        var act = () => table.Update("T05", null, 1, 2);

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        table.Chairs.Should().OnlyContain(c => c.IsActive);
    }
}
