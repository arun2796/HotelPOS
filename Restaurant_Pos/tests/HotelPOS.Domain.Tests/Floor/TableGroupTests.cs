using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Domain.Tests.Floor;

// Phase 5 Task 1 (FLR-014, FLR-015): joined tables are one TableGroup. A table is in at most one active group, and every join rule
// lives in the group, not in the table.
public class TableGroupTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private static Table NewTable(int id, string code, int capacity = 4) => new(code, null, sectionId: 1, capacity: capacity) { Id = id };

    private static TableGroup OpenWith(Table primary, params Table[] members)
    {
        var group = TableGroup.Open(primary, Now);
        foreach (var member in members)
        {
            group.Join(member, Now);
        }

        return group;
    }

    [Fact]
    public void Open_MakesAnActiveGroupWhoseOnlyMemberIsThePrimary()
    {
        var t01 = NewTable(1, "T01");

        var group = TableGroup.Open(t01, Now);

        group.Status.Should().Be(TableGroupStatus.Active);
        group.PrimaryTableId.Should().Be(1);
        group.PrimaryOrderId.Should().BeNull();
        group.OpenedAtUtc.Should().Be(Now);
        group.Members.Should().ContainSingle(m => m.TableId == 1 && m.IsPrimary && m.LeftAtUtc == null);
    }

    [Fact]
    public void Join_MakesTheTableAMember_AndKeepsTheLegacyColumnsInStep()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02", 6);
        var group = TableGroup.Open(t01, Now);

        var added = group.Join(t02, Now);

        added.Should().BeTrue();
        group.ActiveTableIds.Should().BeEquivalentTo(new[] { 1, 2 });
        t02.MergedIntoTableId.Should().Be(1, "older clients and queries still read the merge pointer");
        t01.MergedTables.Should().Contain(t02);
        t02.Status.Should().Be(TableStatus.Occupied);
    }

    [Fact]
    public void Join_OfAMemberAlreadyInTheGroup_IsAQuietNoOp()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var group = OpenWith(t01, t02);

        var added = group.Join(t02, Now);

        added.Should().BeFalse();
        group.Members.Count(m => m.LeftAtUtc == null).Should().Be(2);
    }

    [Theory]
    [InlineData("OutOfService", ErrorCodes.TableNotAvailable)]
    [InlineData("Billing", ErrorCodes.InvalidStateTransition)]
    [InlineData("ForeignOccupiedChair", ErrorCodes.TableHasOtherGuests)]
    [InlineData("SeatedWithoutOrder", ErrorCodes.TableHasOtherGuests)]
    [InlineData("HasOrder", ErrorCodes.TableGroupHasSeparateOrder)]
    [InlineData("Inactive", ErrorCodes.TableNotAvailable)]
    public void Join_RefusesOutOfServiceBillingAndForeignOccupied(string companionState, string expectedCode)
    {
        var t01 = NewTable(1, "T01");
        var companion = NewTable(2, "T02");
        switch (companionState)
        {
            case "OutOfService":
                companion.SetOutOfService();
                break;
            case "Billing":
                TableOccupancy.Apply(companion, new[] { new GroupState(7, OrderStatus.BillRequested, 2, Now, false) }, 0, Now);
                companion.Status.Should().Be(TableStatus.Billing);
                break;
            case "ForeignOccupiedChair":
                companion.Chairs[0].Occupy();
                break;
            case "SeatedWithoutOrder":
                companion.Occupy(2, Now);
                break;
            case "HasOrder":
                TableOccupancy.Apply(companion, new[] { new GroupState(7, OrderStatus.Preparing, 2, Now, false) }, 2, Now);
                break;
            case "Inactive":
                companion.Deactivate();
                break;
        }

        var group = TableGroup.Open(t01, Now);
        var act = () => group.Join(companion, Now);

        act.Should().Throw<DomainException>().Which.Code.Should().Be(expectedCode);
        group.ActiveTableIds.Should().Equal(1);
        companion.MergedIntoTableId.Should().BeNull();
    }

    [Theory]
    [InlineData("OutOfService")]
    [InlineData("Billing")]
    [InlineData("PaidSeated")]
    public void Open_RefusesAPrimaryThatCannotLeadAParty(string primaryState)
    {
        var t01 = NewTable(1, "T01");
        switch (primaryState)
        {
            case "OutOfService":
                t01.SetOutOfService();
                break;
            case "Billing":
                TableOccupancy.Apply(t01, new[] { new GroupState(7, OrderStatus.BillRequested, 2, Now, false) }, 2, Now);
                break;
            case "PaidSeated":
                t01.Chairs[0].Occupy();
                t01.Chairs[0].MarkPaidSeated();
                break;
        }

        var act = () => TableGroup.Open(t01, Now);

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void Join_RefusesAPrimaryOfAnotherGroup_NoCycleCanForm()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var t03 = NewTable(3, "T03");
        var first = OpenWith(t01, t02);
        var second = TableGroup.Open(t03, Now);

        var act = () => second.Join(t01, Now);

        act.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.TableHasOtherGuests);
        first.ActiveTableIds.Should().BeEquivalentTo(new[] { 1, 2 });
        t01.MergedIntoTableId.Should().BeNull("a primary is never also a member");
    }

    [Fact]
    public void Join_RefusesAMemberOfAnotherGroup_AndTheTableItself()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var t03 = NewTable(3, "T03");
        OpenWith(t01, t02);
        var second = TableGroup.Open(t03, Now);

        var steal = () => second.Join(t02, Now);
        var self = () => second.Join(t03, Now);

        steal.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.TableHasOtherGuests);
        self.Should().Throw<DomainException>();
    }

    [Fact]
    public void Join_WithAReservationSoon_NeedsTheOverride()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var group = TableGroup.Open(t01, Now);

        var refused = () => group.Join(t02, Now, reservedSoon: true);
        refused.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.TableReservedSoon);
        group.ActiveTableIds.Should().Equal(1);

        group.Join(t02, Now, reservedSoon: true, overrideReservation: true).Should().BeTrue();
        group.ActiveTableIds.Should().BeEquivalentTo(new[] { 1, 2 });
    }

    [Fact]
    public void Join_IsRefusedOnceTheGroupIsClosed()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var t03 = NewTable(3, "T03");
        var group = OpenWith(t01, t02);
        group.Close(Now);

        var afterClose = () => group.Join(t03, Now);

        afterClose.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    public void Remove_RefusedWhileChairsActive_AndFreesTheTableOtherwise()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var group = OpenWith(t01, t02);

        var refused = () => group.Remove(t02, tableHasActiveChairs: true, Now);
        refused.Should().Throw<DomainException>().Which.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        group.ActiveTableIds.Should().BeEquivalentTo(new[] { 1, 2 });
        t02.MergedIntoTableId.Should().Be(1);

        group.Remove(t02, tableHasActiveChairs: false, Now);

        group.ActiveTableIds.Should().Equal(1);
        group.Members.Single(m => m.TableId == 2).LeftAtUtc.Should().Be(Now);
        t02.MergedIntoTableId.Should().BeNull();
        t02.Status.Should().Be(TableStatus.Available);
        t01.MergedTables.Should().BeEmpty();
    }

    [Fact]
    public void Remove_OfThePrimaryOrAStranger_IsRefused()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var t09 = NewTable(9, "T09");
        var group = OpenWith(t01, t02);

        var primary = () => group.Remove(t01, tableHasActiveChairs: false, Now);
        var stranger = () => group.Remove(t09, tableHasActiveChairs: false, Now);

        primary.Should().Throw<DomainException>();
        stranger.Should().Throw<DomainException>();
    }

    [Fact]
    public void Close_ReleasesEveryMember_AndFreesTheCompanionTables()
    {
        var t01 = NewTable(1, "T01");
        var t02 = NewTable(2, "T02");
        var t03 = NewTable(3, "T03");
        var group = OpenWith(t01, t02, t03);

        group.Close(Now);

        group.Status.Should().Be(TableGroupStatus.Closed);
        group.ClosedAtUtc.Should().Be(Now);
        group.Members.Should().OnlyContain(m => m.LeftAtUtc == Now);
        group.ActiveTableIds.Should().BeEmpty();
        new[] { t02, t03 }.Should().OnlyContain(t => t.MergedIntoTableId == null && t.Status == TableStatus.Available);
        t01.MergedTables.Should().BeEmpty();
    }
}
