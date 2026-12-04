using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor.Commands;
using HotelPOS.Application.Features.Reservations.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Tests.Floor;

// Phase 4 Task 7 (FLR-018): a reservation holds real chairs (ReservationChairs rows), the database refuses two bookings of the
// same chair over the same time, a party must fit the chairs it asks for, and the refusal names the chairs.
public class ReservationIntegrityTests : DatabaseTestBase
{
    public ReservationIntegrityTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        CurrentUser.SignIn(await AdminIdAsync(), "admin", Roles.Admin);
    }

    private async Task<TableDto> TableAsync(string code)
    {
        var section = (await SendAsync(new CreateSectionCommand(new CreateSectionRequest { Name = "Sec " + code, SortOrder = 1 }))).Value;
        var created = await SendAsync(new CreateTableCommand(new CreateTableRequest { Code = code, SectionId = section.Id, Capacity = 4 }));
        created.IsSuccess.Should().BeTrue(created.Error?.Message);
        return created.Value;
    }

    private Task<Result<ReservationDto>> BookAsync(int tableId, int partySize, int hoursFromNow, int hours, params int[] chairs) =>
        SendAsync(new CreateReservationCommand(new CreateReservationRequest
        {
            TableId = tableId,
            CustomerName = "Guest " + Guid.NewGuid().ToString("N")[..4],
            CustomerPhone = "9876543210",
            PartySize = partySize,
            StartTimeUtc = Clock.UtcNow.AddHours(hoursFromNow),
            EndTimeUtc = Clock.UtcNow.AddHours(hoursFromNow + hours),
            ChairNumbers = chairs,
        }));

    private Task<List<ReservationChair>> RowsAsync(int reservationId) =>
        QueryAsync(db => db.ReservationChairs.AsNoTracking().Include(rc => rc.Chair).Where(rc => rc.ReservationId == reservationId).OrderBy(rc => rc.Chair!.Number).ToListAsync());

    [Fact]
    public async Task OverlappingReservationsForTheSameChair_AreRefused_NamingTheChair()
    {
        var table = await TableAsync("R10");
        var first = await BookAsync(table.Id, 2, 3, 2, 1, 2);
        first.IsSuccess.Should().BeTrue(first.Error?.Message);
        (await RowsAsync(first.Value.Id)).Select(r => r.Chair!.Number).Should().Equal(1, 2);

        var clash = await BookAsync(table.Id, 2, 4, 2, 2, 3);

        clash.IsFailure.Should().BeTrue();
        clash.Error!.Code.Should().Be(ErrorCodes.Duplicate);
        clash.Error.Message.Should().Contain("R10-C2").And.NotContain("R10-C3");

        (await BookAsync(table.Id, 2, 4, 2, 3, 4)).IsSuccess.Should().BeTrue("other chairs, same time");
        (await BookAsync(table.Id, 2, 5, 2, 1, 2)).IsSuccess.Should().BeTrue("same chairs once the first booking has ended");
    }

    [Fact]
    public async Task AWholeTableBooking_HoldsEveryChair()
    {
        var table = await TableAsync("R11");
        var whole = await BookAsync(table.Id, 3, 3, 2);
        whole.IsSuccess.Should().BeTrue(whole.Error?.Message);
        (await RowsAsync(whole.Value.Id)).Should().HaveCount(4);

        var single = await BookAsync(table.Id, 1, 4, 1, 4);
        single.IsFailure.Should().BeTrue();
        single.Error!.Message.Should().Contain("R11-C4");
    }

    // The Linux CI run lost the race as a PostgreSQL deadlock, and the answer said only "Table R12 is already booked". A lost race must
    // name the chairs whether the database can still be asked (only the chairs really held) or not (its transaction is aborted after
    // the deadlock: the chairs this booking asked for).
    [Fact]
    public async Task ALostRace_NamesTheChairs_EvenWhenTheTransactionIsUnusable()
    {
        var table = await TableAsync("R13");
        (await BookAsync(table.Id, 1, 3, 2, 1)).IsSuccess.Should().BeTrue();
        var start = Clock.UtcNow.AddHours(3);
        var end = start.AddHours(2);

        var healthy = await QueryAsync(async db =>
        {
            var entity = await db.Tables.Include(t => t.Chairs).SingleAsync(t => t.Id == table.Id);
            return await Features.Reservations.ReservationChairRows.RaceLostAsync(db, entity, new[] { 1, 2 }, start, end, null, CancellationToken.None);
        });
        healthy.Code.Should().Be(ErrorCodes.Duplicate);
        healthy.Message.Should().Contain("R13-C1").And.NotContain("R13-C2", "only the chair the winner holds is named when the database can answer");

        var aborted = await QueryAsync(async db =>
        {
            var entity = await db.Tables.Include(t => t.Chairs).SingleAsync(t => t.Id == table.Id);
            await using var tx = await db.Database.BeginTransactionAsync();
            var broke = async () => await db.Database.ExecuteSqlRawAsync("SELECT 1/0");
            await broke.Should().ThrowAsync<Exception>();
            return await Features.Reservations.ReservationChairRows.RaceLostAsync(db, entity, new[] { 1 }, start, end, null, CancellationToken.None);
        });
        aborted.Code.Should().Be(ErrorCodes.Duplicate);
        aborted.Message.Should().Contain("R13-C1");
    }

    [Fact]
    public async Task ConcurrentBookingsSameChair_OneWins()
    {
        var table = await TableAsync("R12");
        var gate = new TaskCompletionSource();
        var a = Task.Run(async () =>
        {
            await gate.Task;
            return await BookAsync(table.Id, 1, 3, 2, 1);
        });
        var b = Task.Run(async () =>
        {
            await gate.Task;
            return await BookAsync(table.Id, 1, 3, 2, 1);
        });
        gate.SetResult();
        var results = await Task.WhenAll(a, b);

        results.Count(r => r.IsSuccess).Should().Be(1);
        var loser = results.Single(r => r.IsFailure).Error!;
        loser.Code.Should().Be(ErrorCodes.Duplicate);
        loser.Message.Should().Contain("R12-C1");
        (await QueryAsync(db => db.ReservationChairs.CountAsync(rc => rc.Chair!.Table!.Code == "R12" && rc.Status == ReservationStatus.Booked)))
            .Should().Be(1);
    }

    [Fact]
    public async Task TheDatabaseItselfRefusesTwoBookedRowsForOneChairAndTime()
    {
        var table = await TableAsync("R13");
        var first = (await BookAsync(table.Id, 1, 3, 2, 1)).Value;
        var chairId = (await RowsAsync(first.Id)).Single().ChairId;
        var other = (await BookAsync(table.Id, 1, 8, 1, 2)).Value;

        var insert = async () => await QueryAsync(async db =>
        {
            db.ReservationChairs.Add(new ReservationChair(other.Id, chairId, first.StartTimeUtc.AddMinutes(30), first.EndTimeUtc, ReservationStatus.Booked));
            await db.SaveChangesAsync();
            return 0;
        });

        var thrown = await insert.Should().ThrowAsync<DbUpdateException>();
        thrown.Which.InnerException!.Message.Should().Contain("exclusion constraint");
    }

    [Fact]
    public async Task PartyLargerThanSelectedChairs_IsRefused()
    {
        var table = await TableAsync("R14");

        var tooMany = await BookAsync(table.Id, 3, 3, 2, 1, 2);
        tooMany.IsFailure.Should().BeTrue();
        tooMany.Error!.Code.Should().Be(ErrorCodes.ValidationError);
        tooMany.Error.Message.Should().Contain("3").And.Contain("2");

        (await BookAsync(table.Id, 5, 3, 2)).IsFailure.Should().BeTrue("a table of four cannot take a party of five");
        (await BookAsync(table.Id, 2, 3, 2, 1, 2)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task CancelledOrSeatedReservation_ReleasesItsChairsForANewBooking()
    {
        var table = await TableAsync("R15");
        var first = (await BookAsync(table.Id, 2, 3, 2, 1, 2)).Value;
        (await BookAsync(table.Id, 2, 3, 2, 1, 2)).IsFailure.Should().BeTrue();

        var cancelled = await SendAsync(new CancelReservationCommand(first.Id, new CancelReservationRequest { Reason = "changed plans", RowVersion = first.RowVersion }));
        cancelled.IsSuccess.Should().BeTrue(cancelled.Error?.Message);

        (await RowsAsync(first.Id)).Should().OnlyContain(r => r.Status == ReservationStatus.Cancelled);
        (await BookAsync(table.Id, 2, 3, 2, 1, 2)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task UpdatingAReservation_MovesItsChairRows_AndIgnoresItself()
    {
        var table = await TableAsync("R16");
        var booked = (await BookAsync(table.Id, 2, 3, 2, 1, 2)).Value;

        var moved = await SendAsync(new UpdateReservationCommand(booked.Id, new UpdateReservationRequest
        {
            TableId = table.Id,
            CustomerName = booked.CustomerName,
            CustomerPhone = booked.CustomerPhone,
            PartySize = 2,
            StartTimeUtc = booked.StartTimeUtc,
            EndTimeUtc = booked.EndTimeUtc,
            ChairNumbers = new[] { 2, 3 },
            RowVersion = booked.RowVersion,
        }));

        moved.IsSuccess.Should().BeTrue(moved.Error?.Message);
        (await RowsAsync(booked.Id)).Select(r => r.Chair!.Number).Should().Equal(2, 3);
        (await BookAsync(table.Id, 1, 3, 2, 1)).IsSuccess.Should().BeTrue("chair 1 was given up by the update");
    }
}
