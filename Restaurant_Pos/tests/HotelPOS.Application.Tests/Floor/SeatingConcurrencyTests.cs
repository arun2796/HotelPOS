using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Queries;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Tests.Floor;

// Phase 4 Task 3 (TC5, FLR-010, FLR-022): seating is serialised per table, so two groups choosing different chairs never
// collide, and the loser of a real clash is told exactly which chair is gone.
public class SeatingConcurrencyTests : FloorGroupTestBase
{
    public SeatingConcurrencyTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    // Both seatings start at the same moment, each in its own scope (its own DbContext and transaction), like two terminals.
    private async Task<Result<OrderDetailDto>[]> RaceAsync(Venue v, int tableId, int[] first, int[] second)
    {
        var gate = new TaskCompletionSource();
        var a = Task.Run(async () =>
        {
            await gate.Task;
            return await TryGroupAsync(v, tableId, first, guests: first.Length, submit: false);
        });
        var b = Task.Run(async () =>
        {
            await gate.Task;
            return await TryGroupAsync(v, tableId, second, guests: second.Length, submit: false);
        });
        gate.SetResult();
        return await Task.WhenAll(a, b);
    }

    [Fact]
    public async Task TwoWaitersSameChairConcurrently_OneWins_LoserGetsChairConflictNamingTheChair()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];

        var results = await RaceAsync(v, tableId, new[] { 3 }, new[] { 3 });

        results.Count(r => r.IsSuccess).Should().Be(1, "exactly one waiter gets the chair");
        var error = results.Single(r => r.IsFailure).Error!;
        error.Code.Should().Be(ErrorCodes.ChairConflict);
        error.Message.Should().Contain("T01-C3");
        var conflict = error.Data.Should().BeOfType<ChairConflictDto>().Subject;
        conflict.TableCode.Should().Be("T01");
        conflict.ChairNumbers.Should().Equal(3);
        conflict.ChairLabels.Should().Equal("T01-C3");
        conflict.HeldByBillLetter.Should().NotBeNullOrEmpty();
        (await LinksAsync((await QueryAsyncOrderIdsAsync(tableId)).Single())).Should().ContainSingle(l => l.IsActive);
    }

    [Fact]
    public async Task TwoWaitersDifferentChairsSameTableConcurrently_BothSucceed()
    {
        var v = await VenueAsync(5);

        // Several tables, so one lucky interleaving cannot hide the old false conflict (the table row version).
        foreach (var tableId in v.Tables)
        {
            var results = await RaceAsync(v, tableId, new[] { 1 }, new[] { 3 });

            results.Should().OnlyContain(r => r.IsSuccess, "different chairs never clash (FLR-010): {0}", string.Join(" | ", results.Where(r => r.IsFailure).Select(r => r.Error!.Message)));
            var table = await TableAsync(tableId);
            table.GuestCount.Should().Be(2);
            (await ChairStatusesAsync(tableId)).Should().Equal(
                HotelPOS.Contracts.Enums.ChairStatus.Occupied, HotelPOS.Contracts.Enums.ChairStatus.Free,
                HotelPOS.Contracts.Enums.ChairStatus.Occupied, HotelPOS.Contracts.Enums.ChairStatus.Free);
            var letters = (await QueryAsyncOrderIdsAsync(tableId)).Count;
            letters.Should().Be(2);
        }
    }

    [Fact]
    public async Task AssigningAChairAnotherGroupHolds_NamesTheChair()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        await GroupAsync(v, tableId, new[] { 1 }, guests: 1, submit: false);
        var b = await GroupAsync(v, tableId, new[] { 2 }, guests: 1, submit: false);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var result = await SendAsync(new AssignOrderChairsCommand(b.Id, new AssignOrderChairsRequest { ChairNumbers = new[] { 1 } }));

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(ErrorCodes.ChairConflict);
        result.Error.Message.Should().Contain("T01-C1");
        result.Error.Data.Should().BeOfType<ChairConflictDto>().Which.ChairLabels.Should().Equal("T01-C1");
    }

    [Fact]
    public async Task TheChairsOfATable_CarryTheirQualifiedLabel()
    {
        var v = await VenueAsync(1);
        var tableId = v.Tables[0];
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);

        var detail = (await SendAsync(new GetTableQuery(tableId))).Value;

        detail.Table.Chairs.Select(c => c.Label).Should().Equal("T01-C1", "T01-C2", "T01-C3", "T01-C4");
        detail.Table.Chairs.Should().OnlyContain(c => c.TableCode == "T01");
    }

    private Task<List<int>> QueryAsyncOrderIdsAsync(int tableId) =>
        QueryAsync(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            db.Orders.Where(o => o.TableId == tableId).Select(o => o.Id)));
}
