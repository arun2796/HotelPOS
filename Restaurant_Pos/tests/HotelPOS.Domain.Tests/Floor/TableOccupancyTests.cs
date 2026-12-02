using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Domain.Tests.Floor;

// FLR-013: the table shows what its most urgent group needs, and counts everybody still seated.
public class TableOccupancyTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private static Table NewTable() => new("T01", null, 1, 4) { Id = 1 };

    private static GroupState Group(int id, OrderStatus status, int guests = 2, int minutesAgo = 0, bool anyReady = false) =>
        new(id, status, guests, Now.AddMinutes(-minutesAgo), anyReady);

    [Fact]
    public void TwoGroups_ReadyAndOrdering_TableShowsReady()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, new[] { Group(1, OrderStatus.Ready, 2, 30), Group(2, OrderStatus.Draft, 1, 1) }, 3, Now);

        table.Status.Should().Be(TableStatus.Ready);
    }

    [Fact]
    public void TwoGroups_GroupAReadyBecauseOneTicketIsReady_BStillPreparing_TableShowsReady()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, new[] { Group(1, OrderStatus.Preparing, 2, 30, anyReady: true), Group(2, OrderStatus.Submitted, 1, 1) }, 3, Now);

        table.Status.Should().Be(TableStatus.Ready);
    }

    [Theory]
    [InlineData(OrderStatus.Ready, OrderStatus.BillRequested, TableStatus.Ready)]
    [InlineData(OrderStatus.BillRequested, OrderStatus.Preparing, TableStatus.Billing)]
    [InlineData(OrderStatus.Billed, OrderStatus.Draft, TableStatus.Billing)]
    [InlineData(OrderStatus.Preparing, OrderStatus.Draft, TableStatus.Preparing)]
    [InlineData(OrderStatus.Draft, OrderStatus.Served, TableStatus.Ordering)]
    [InlineData(OrderStatus.Served, OrderStatus.Served, TableStatus.Occupied)]
    public void TheMostUrgentGroupWins_ReadyBillingPreparingOrderingOccupied(OrderStatus a, OrderStatus b, TableStatus expected)
    {
        var table = NewTable();

        TableOccupancy.Apply(table, new[] { Group(1, a), Group(2, b) }, 2, Now);

        table.Status.Should().Be(expected);
    }

    [Fact]
    public void OneGroupPaidOut_OtherStillPreparing_TableShowsPreparing()
    {
        var table = NewTable();
        TableOccupancy.Apply(table, new[] { Group(1, OrderStatus.BillRequested, 2, 30), Group(2, OrderStatus.Preparing, 1, 5) }, 3, Now);
        table.Status.Should().Be(TableStatus.Billing);

        // Group 1 is paid and no longer active; group 2 is still being cooked.
        TableOccupancy.Apply(table, new[] { Group(2, OrderStatus.Preparing, 1, 5) }, 1, Now);

        table.Status.Should().Be(TableStatus.Preparing);
        table.GuestCount.Should().Be(1);
        table.CurrentOrderId.Should().Be(2);
    }

    [Fact]
    public void NoGroups_NoOccupiedChairs_TableAvailable()
    {
        var table = NewTable();
        TableOccupancy.Apply(table, new[] { Group(1, OrderStatus.Served, 3) }, 3, Now);

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 0, Now);

        table.Status.Should().Be(TableStatus.Available);
        table.GuestCount.Should().BeNull();
        table.OccupiedAt.Should().BeNull();
        table.CurrentOrderId.Should().BeNull();
    }

    [Fact]
    public void NoGroups_ButAnOccupiedChair_TableStaysOccupied()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 2, Now);

        table.Status.Should().Be(TableStatus.Occupied);
        table.CurrentOrderId.Should().BeNull("a table with seated guests but no order can still be released by hand");
    }

    [Fact]
    public void NoGroups_GuestsSeatedBeforeTheOrder_KeepTheTableOccupiedWithTheirCount()
    {
        var table = NewTable();
        table.Occupy(3, Now);
        TableOccupancy.Apply(table, new[] { Group(1, OrderStatus.Draft, 3) }, 0, Now);

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 0, Now, keepSeated: true);

        table.Status.Should().Be(TableStatus.Occupied);
        table.GuestCount.Should().Be(3);
    }

    [Fact]
    public void GuestCount_IsTheSumOfActiveGroups()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, new[] { Group(1, OrderStatus.Served, 2), Group(2, OrderStatus.Draft, 1), Group(3, OrderStatus.Preparing, 1) }, 4, Now);

        table.GuestCount.Should().Be(4);
    }

    [Fact]
    public void CurrentOrderId_IsTheOldestActiveGroup()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, new[] { Group(7, OrderStatus.Draft, 1, 1), Group(5, OrderStatus.Served, 2, 40), Group(9, OrderStatus.Ready, 1, 10) }, 4, Now);

        table.CurrentOrderId.Should().Be(5);
    }

    [Fact]
    public void AnOutOfServiceTable_IsLeftAlone()
    {
        var table = NewTable();
        table.SetOutOfService();

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 0, Now);

        table.Status.Should().Be(TableStatus.OutOfService);
    }

    [Fact]
    public void ATableTheOrderIsNotOn_StillRefusesAChairOrderWhenOutOfService()
    {
        var table = NewTable();
        table.SetOutOfService();

        table.Invoking(t => t.EnsureCanTakeChairOrder()).Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.TableNotAvailable);
    }

    // Phase 4 Task 2: a paid group that is still sitting keeps the table occupied; once everybody left and only
    // chairs being wiped remain, the table shows Cleaning instead of Available.
    [Fact]
    public void NoActiveGroup_ButChairsBeingCleaned_TableShowsCleaning()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), occupiedChairCount: 0, Now, keepSeated: false, cleaningChairCount: 2);

        table.Status.Should().Be(TableStatus.Cleaning);
        table.GuestCount.Should().BeNull();
        table.CurrentOrderId.Should().BeNull();
    }

    [Fact]
    public void NoActiveGroup_NothingToClean_TableIsAvailable()
    {
        var table = NewTable();
        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 0, Now, false, cleaningChairCount: 1);

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), 0, Now, false, cleaningChairCount: 0);

        table.Status.Should().Be(TableStatus.Available);
    }

    [Fact]
    public void NoActiveGroup_PaidSeatedChairsStillInUse_TableStaysOccupiedEvenIfOthersAreBeingCleaned()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, Array.Empty<GroupState>(), occupiedChairCount: 2, Now, false, cleaningChairCount: 2);

        table.Status.Should().Be(TableStatus.Occupied);
    }

    [Fact]
    public void ActiveGroupPresent_CleaningChairsDoNotChangeTheStatus()
    {
        var table = NewTable();

        TableOccupancy.Apply(table, new[] { Group(1, OrderStatus.Preparing) }, 1, Now, false, cleaningChairCount: 2);

        table.Status.Should().Be(TableStatus.Preparing);
    }
}
