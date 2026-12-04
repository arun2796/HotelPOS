using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Reservations;

// The chairs a reservation holds (FLR-018): one ReservationChairs row per chair, copied start/end/status so the database refuses two Booked
// holds of one chair over overlapping times. A booking that names no chairs holds every active chair of its table.
internal static class ReservationChairRows
{
    // The name of the exclusion constraint created by migration Phase40_ReservationChairs.
    public const string ExclusionConstraint = "EX_ReservationChairs_ChairId_Window";

    public static bool IsExclusionViolation(DbUpdateException ex) =>
        ex.InnerException?.Message.Contains(ExclusionConstraint, StringComparison.OrdinalIgnoreCase) == true;

    // Two bookings of the same chair racing can also lose as a PostgreSQL deadlock (40P01, "deadlock detected") instead of an exclusion
    // violation; the database has already rolled the loser back, and the caller treats it exactly like a lost booking race. Found by the
    // Phase 19 full-suite run (ReservationIntegrityTests.ConcurrentBookingsSameChair_OneWins). Matched by message: the Application project
    // has no Npgsql reference, and the wrapper type depends on whether retries are enabled.
    public static bool IsDeadlock(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains("deadlock detected", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("40P01", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The party must fit what it asks for: the chairs picked, or (no chairs picked) the whole table.
    public static AppError? CapacityError(Table table, int partySize, IReadOnlyCollection<int> chairNumbers)
    {
        var picked = chairNumbers.Where(n => n > 0).Distinct().Count();
        if (picked > 0)
        {
            return partySize > picked
                ? AppErrors.Validation("partySize", $"A party of {partySize} does not fit the {picked} chair{(picked == 1 ? string.Empty : "s")} chosen on table {table.Code}. Choose more chairs.")
                : null;
        }

        var seats = table.Chairs.Count(c => c.IsActive);
        if (seats == 0)
        {
            seats = table.Capacity;
        }

        return partySize > seats
            ? AppErrors.Validation("partySize", $"Table {table.Code} has {seats} seat{(seats == 1 ? string.Empty : "s")}, so a party of {partySize} does not fit. Choose a bigger table.")
            : null;
    }

    public static List<Chair> TargetChairs(Table table, IReadOnlyCollection<int> chairNumbers) =>
        table.Chairs.Where(c => c.IsActive && (chairNumbers.Count == 0 || chairNumbers.Contains(c.Number))).OrderBy(c => c.Number).ToList();

    // Another Booked reservation already holds one of these chairs in the window: say which chairs.
    public static async Task<AppError?> ClashAsync(IAppDbContext db, Table table, IReadOnlyCollection<int> chairNumbers, DateTime startUtc, DateTime endUtc, int? excludeReservationId, CancellationToken ct)
    {
        var targets = TargetChairs(table, chairNumbers);
        var ids = targets.Select(c => c.Id).ToList();
        var held = await db.ReservationChairs.AsNoTracking()
            .Where(rc => ids.Contains(rc.ChairId)
                && rc.Status == ReservationStatus.Booked
                && (excludeReservationId == null || rc.ReservationId != excludeReservationId)
                && rc.StartTimeUtc < endUtc
                && rc.EndTimeUtc > startUtc)
            .Select(rc => rc.ChairId)
            .Distinct()
            .ToListAsync(ct);
        if (held.Count == 0)
        {
            return null;
        }

        var labels = targets.Where(c => held.Contains(c.Id)).Select(c => ChairDto.LabelFor(table.Code, c.Number)).ToList();
        return ChairsTaken(labels);
    }

    // The answer for a booking that lost a race for its chairs (exclusion violation OR deadlock). It names the chairs, like any other
    // clash (FLR-022): first the chairs the database says are now held; when the database cannot answer — a deadlock can leave the
    // surrounding transaction aborted — the chairs this booking asked for, one of which the winner took. Found by the Linux CI run,
    // where the race lost as a deadlock and the earlier fallback said only "Table R12 is already booked".
    public static async Task<AppError> RaceLostAsync(IAppDbContext db, Table table, IReadOnlyCollection<int> chairNumbers, DateTime startUtc, DateTime endUtc, int? excludeReservationId, CancellationToken ct)
    {
        try
        {
            if (await ClashAsync(db, table, chairNumbers, startUtc, endUtc, excludeReservationId, ct) is { } clash)
            {
                return clash;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The transaction is no longer usable after the lost race; name the requested chairs instead.
        }

        var requested = TargetChairs(table, chairNumbers).Select(c => ChairDto.LabelFor(table.Code, c.Number)).ToList();
        return requested.Count > 0
            ? ChairsTaken(requested)
            : AppErrors.Duplicate($"Table {table.Code} is already booked during this time slot.");
    }

    private static AppError ChairsTaken(IReadOnlyList<string> labels) =>
        AppErrors.Duplicate($"{(labels.Count == 1 ? "Chair" : "Chairs")} {string.Join(", ", labels)} {(labels.Count == 1 ? "is" : "are")} already booked during this time slot.");

    // Makes the reservation's rows match its table, chairs and window: rows for chairs it still holds are moved to the new window, the
    // others are removed, new chairs get rows. Call after the reservation itself was created or updated (the table needs its chairs loaded).
    public static async Task SyncAsync(IAppDbContext db, Reservation reservation, Table table, CancellationToken ct)
    {
        var targets = TargetChairs(table, reservation.GetChairNumbers());
        var existing = reservation.Id == 0
            ? new List<ReservationChair>()
            : await db.ReservationChairs.Where(rc => rc.ReservationId == reservation.Id).ToListAsync(ct);

        foreach (var row in existing.Where(r => targets.All(c => c.Id != r.ChairId)))
        {
            db.ReservationChairs.Remove(row);
        }

        foreach (var chair in targets)
        {
            var row = existing.FirstOrDefault(r => r.ChairId == chair.Id);
            if (row is null)
            {
                db.ReservationChairs.Add(new ReservationChair(reservation, chair));
            }
            else
            {
                row.Reschedule(reservation.StartTimeUtc, reservation.EndTimeUtc, reservation.Status);
            }
        }
    }

    // The reservation was seated, cancelled, missed or released: its rows follow, so the chairs can be booked again.
    public static async Task FollowStatusAsync(IAppDbContext db, Reservation reservation, CancellationToken ct)
    {
        var rows = await db.ReservationChairs.Where(rc => rc.ReservationId == reservation.Id).ToListAsync(ct);
        foreach (var row in rows)
        {
            row.SetStatus(reservation.Status);
        }
    }
}
