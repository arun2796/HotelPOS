using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Application.Tests.Floor;

// Phase 4 Task 2 (FLR-004, TC6, TC8, BD-01): paying is not leaving. A paid group keeps its chairs until it is marked
// departed (or the release minutes pass); one group's payment or departure never touches another group's chairs.
public class ChairLifecycleTests : FloorGroupTestBase
{
    public ChairLifecycleTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // The spec example: T01 has four chairs; A = chairs 1+2, B = chair 3, C = chair 4.
    private async Task<(Venue V, int TableId, int A, int B, int C)> ThreeGroupsAsync()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        var b = await GroupAsync(v, tableId, new[] { 3 }, guests: 1, submit: true);
        var c = await GroupAsync(v, tableId, new[] { 4 }, guests: 1, submit: true);
        return (v, tableId, a.Id, b.Id, c.Id);
    }

    [Fact]
    public async Task PayingGroupA_LeavesBAndCUntouched_AndAChairsPaidSeated()
    {
        var (v, tableId, a, b, c) = await ThreeGroupsAsync();

        await PayAsync(v, a);

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Occupied, ChairStatus.Occupied);
        (await LinksAsync(a)).Should().OnlyContain(l => l.IsActive, "the paid group still holds its chairs until it leaves");
        (await LinksAsync(b)).Should().ContainSingle(l => l.IsActive);
        (await LinksAsync(c)).Should().ContainSingle(l => l.IsActive);
        var table = await TableAsync(tableId);
        table.Status.Should().NotBe(TableStatus.Available);
        table.GuestCount.Should().Be(2, "B and C are the groups still being served");
        (await QueryAsync(db => db.Orders.FindAsync(b).AsTask()))!.Status.Should().Be(OrderStatus.Submitted);
        (await QueryAsync(db => db.Orders.FindAsync(c).AsTask()))!.Status.Should().Be(OrderStatus.Submitted);
    }

    [Fact]
    public async Task PayingTheOnlyGroup_KeepsTheTableOccupiedWhileTheyStillSit()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);

        await PayAsync(v, a.Id);

        var table = await TableAsync(tableId);
        table.Status.Should().Be(TableStatus.Occupied);
        table.CurrentOrderId.Should().BeNull();
    }

    // UAT-04 (owner trial 2026-12-08): Table 02 showed Available while chairs 1, 2 and 4 were still PaidSeated. "Release table" accepted an
    // Occupied table with no current order, which is exactly a paid group still sitting. It is refused now; Mark departed frees the chairs.
    [Fact]
    public async Task ReleasingATable_WhileAPaidGroupStillSits_IsRefused_AndMarkDepartedStillFreesIt()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2, 4 }, guests: 3, submit: true);
        await PayAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var released = await SendAsync(new ReleaseTableCommand(tableId));

        released.IsFailure.Should().BeTrue("the paid group still holds chairs 1, 2 and 4");
        released.Error!.Message.Should().Contain("chairs 1,2,4").And.Contain("has paid and is still seated").And.Contain("Mark the group departed");
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Free, ChairStatus.PaidSeated);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Occupied, "a partly occupied table is never shown as Available");

        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task DepartedGroup_FreesOnlyItsChairs()
    {
        var (v, tableId, a, b, _) = await ThreeGroupsAsync();
        await PayAsync(v, a);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var departed = await SendAsync(new MarkGroupDepartedCommand(a));

        departed.IsSuccess.Should().BeTrue(departed.Error?.Message);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Free, ChairStatus.Occupied, ChairStatus.Occupied);
        (await LinksAsync(a)).Should().OnlyContain(l => !l.IsActive && l.ReleaseReason == ChairReleaseReason.Departed && l.ReleasedAtUtc != null);
        (await LinksAsync(b)).Should().ContainSingle(l => l.IsActive);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Preparing);
    }

    [Fact]
    public async Task DepartingTheLastGroup_FreesTheTable()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        var table = await TableAsync(tableId);
        table.Status.Should().Be(TableStatus.Available);
        table.GuestCount.Should().BeNull();
    }

    [Fact]
    public async Task MarkDeparted_BeforePayment_IsRefused_AndChangesNothing()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await SendAsync(new MarkGroupDepartedCommand(a.Id));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Occupied, ChairStatus.Occupied, ChairStatus.Free, ChairStatus.Free);
    }

    [Fact]
    public async Task MarkDeparted_ByAnotherWaiter_IsForbidden_AndAManagerMay()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);
        var other = (await CreateUserAsync("waiter2", "secret1", Roles.Waiter)).Id;
        CurrentUser.SignIn(other, "waiter2", Roles.Waiter);

        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).Error!.Code.Should().Be(ErrorCodes.Forbidden);

        AsManager(v);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task MarkDeparted_Twice_IsAHarmlessNoOp()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: true);
        await PayAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public async Task CleaningRequired_DepartedChairsGoToCleaningUntilMarkedClean()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await SetSettingAsync(SettingKeys.FloorCleaningRequired, "true");
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Cleaning, ChairStatus.Cleaning, ChairStatus.Free, ChairStatus.Free);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Cleaning);

        var chair1 = await ChairIdAsync(tableId, 1);
        var chair2 = await ChairIdAsync(tableId, 2);
        (await SendAsync(new MarkChairsCleanCommand(tableId, new[] { chair1 }))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.Free, ChairStatus.Cleaning, ChairStatus.Free, ChairStatus.Free);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Cleaning, "one chair is still being wiped");

        (await SendAsync(new MarkChairsCleanCommand(tableId, new[] { chair2 }))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task MarkChairsClean_RefusesAChairThatIsNotBeingCleaned()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await SendAsync(new MarkChairsCleanCommand(tableId, new[] { await ChairIdAsync(tableId, 1) }));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.InvalidStateTransition);
    }

    [Fact]
    // Owner decision (final gap closure, BD-29): a paid party's chairs are released ONLY by an explicit "Departed". The Phase 4
    // 60-second auto-depart sweep is gone; no timer, however long the party sits, frees chairs of a party that has ordered or paid.
    public async Task PaidSeatedGroup_IsNeverAutoDeparted_ByAnyTimer()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);

        Clock.Advance(TimeSpan.FromDays(3));
        (await SendAsync(new ExpireDraftHoldsCommand())).Value.Should().Be(0, "the draft-hold timer only ever touches unsent drafts");

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Free, ChairStatus.Free);
        (await LinksAsync(a.Id)).Should().OnlyContain(l => l.IsActive);
        (await TableAsync(tableId)).Status.Should().NotBe(TableStatus.Available);

        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        (await SendAsync(new MarkGroupDepartedCommand(a.Id))).IsSuccess.Should().BeTrue();
        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
    }

    [Fact]
    public void TheAutoDepartSweep_NoLongerExists()
    {
        typeof(MarkGroupDepartedCommand).Assembly.GetTypes()
            .Where(t => t.Name.Contains("ReleasePaidSeated", StringComparison.Ordinal))
            .Should().BeEmpty("chairs of a paid party are released only by an explicit Departed (owner decision)");
    }

    [Fact]
    public async Task LongSittingGroups_KeepTheirChairs_WhateverTheLegacyReleaseSettingSays()
    {
        var (v, tableId, a, b, c) = await ThreeGroupsAsync();
        await SetSettingAsync(SettingKeys.FloorPaidSeatedReleaseMinutes, "5");
        await PayAsync(v, a);

        Clock.Advance(TimeSpan.FromHours(6));
        await SendAsync(new ExpireDraftHoldsCommand());

        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Occupied, ChairStatus.Occupied);
        (await LinksAsync(a)).Should().OnlyContain(l => l.IsActive);
        (await LinksAsync(b)).Should().ContainSingle(l => l.IsActive);
        (await LinksAsync(c)).Should().ContainSingle(l => l.IsActive);
    }

    [Fact]
    public async Task NewGroupCannotTakePaidSeatedChairs()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);
        await PayAsync(v, a.Id);

        var result = await TryGroupAsync(v, tableId, new[] { 2, 3 }, guests: 2, submit: false);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.ChairConflict);
        (await ChairStatusesAsync(tableId)).Should().Equal(ChairStatus.PaidSeated, ChairStatus.PaidSeated, ChairStatus.Free, ChairStatus.Free);

        var free = await TryGroupAsync(v, tableId, new[] { 3, 4 }, guests: 2, submit: false);
        free.IsSuccess.Should().BeTrue(free.Error?.Message);
    }

    [Fact]
    public async Task ReleaseOnPayment_FreesTheChairsAtPaymentAsBefore()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await SetSettingAsync(SettingKeys.FloorReleaseChairsOn, "Payment");
        var a = await GroupAsync(v, tableId, new[] { 1, 2 }, guests: 2, submit: true);

        await PayAsync(v, a.Id);

        (await ChairStatusesAsync(tableId)).Should().OnlyContain(s => s == ChairStatus.Free);
        (await LinksAsync(a.Id)).Should().OnlyContain(l => !l.IsActive && l.ReleaseReason == ChairReleaseReason.Paid);
        (await TableAsync(tableId)).Status.Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task CancellingAnOrder_ReleasesItsChairsWithTheCancelledReason()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        var a = await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        (await SendAsync(new CancelOrderCommand(a.Id, new CancelOrderRequest { Reason = "Guests left" }))).IsSuccess.Should().BeTrue();

        (await LinksAsync(a.Id)).Should().OnlyContain(l => !l.IsActive && l.ReleaseReason == ChairReleaseReason.Cancelled);
    }
}
