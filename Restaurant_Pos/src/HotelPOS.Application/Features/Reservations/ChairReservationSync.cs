using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Reservations;

public sealed class ChairReservationSync
{
    private const int DefaultGraceMinutes = 15;

    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly IAuditService _auditService;
    private readonly IAfterCommit _afterCommit;
    private readonly ReservationEvents _reservationEvents;
    private readonly TableEvents _tableEvents;

    public ChairReservationSync(
        IAppDbContext db,
        IClock clock,
        IAuditTrail audit,
        IAuditService auditService,
        IAfterCommit afterCommit,
        ReservationEvents reservationEvents,
        TableEvents tableEvents)
    {
        _db = db;
        _clock = clock;
        _audit = audit;
        _auditService = auditService;
        _afterCommit = afterCommit;
        _reservationEvents = reservationEvents;
        _tableEvents = tableEvents;
    }

    public async Task ReserveChairsIfActiveWindowAsync(Table table, Reservation reservation, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        if (reservation.Status != ReservationStatus.Booked
            || reservation.StartTimeUtc > now.AddMinutes(ReservationLimits.ReservedSoonWindowMinutes)
            || reservation.EndTimeUtc <= now)
        {
            return;
        }

        var chairs = await _db.Chairs.Where(c => c.TableId == table.Id && c.IsActive).OrderBy(c => c.Number).ToListAsync(ct);
        var nums = reservation.GetChairNumbers();
        var targets = nums.Count > 0 ? chairs.Where(c => nums.Contains(c.Number)).ToList() : chairs;

        var changed = new List<Chair>();
        foreach (var chair in targets)
        {
            if (chair.Status == ChairStatus.Free)
            {
                chair.Reserve();
                changed.Add(chair);
            }
        }

        if (changed.Count > 0)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(changed, table.Code, reservationId: reservation.Id));
        }
    }

    // excludeReservationId: the booking that is ending or moving. A chair that another Booked reservation holds right now (its start is within
    // the "soon" window) stays Reserved: releasing by table used to free the other booking's chairs too (FLR-018).
    public async Task ReleaseReservedChairsAsync(int tableId, IReadOnlyCollection<int> chairNumbers, string tableCode, CancellationToken ct, int? excludeReservationId = null)
    {
        var chairs = await _db.Chairs
            .Where(c => c.TableId == tableId && c.Status == ChairStatus.Reserved)
            .OrderBy(c => c.Number)
            .ToListAsync(ct);
        if (chairs.Count == 0)
        {
            return;
        }

        var targets = chairNumbers.Count > 0 ? chairs.Where(c => chairNumbers.Contains(c.Number)).ToList() : chairs;
        if (excludeReservationId is { } endingId)
        {
            var now = _clock.UtcNow;
            var soon = now.AddMinutes(ReservationLimits.ReservedSoonWindowMinutes);
            var heldByOthers = await _db.ReservationChairs.AsNoTracking()
                .Where(rc => rc.Chair!.TableId == tableId
                    && rc.ReservationId != endingId
                    && rc.Status == ReservationStatus.Booked
                    && rc.StartTimeUtc <= soon
                    && rc.EndTimeUtc > now)
                .Select(rc => rc.ChairId)
                .ToListAsync(ct);
            targets = targets.Where(c => !heldByOthers.Contains(c.Id)).ToList();
        }

        var changed = new List<Chair>();
        foreach (var chair in targets)
        {
            chair.Release();
            changed.Add(chair);
        }

        if (changed.Count > 0)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(changed, tableCode));
        }
    }

    // The hold job (FLR-018 remainder): a booking made days ahead holds its chairs on paper only (ReservationChairs). When its window opens
    // (the start is within ReservedSoonWindowMinutes) the chairs that are still Free become Reserved, so the floor shows them as taken and
    // a walk-in cannot sit on them. Chairs that are occupied stay with the party sitting there; a booking already past its grace time is left
    // for the overdue sweep. Safe to run every tick: it only touches Free chairs. Returns how many chairs it reserved.
    public async Task<int> ReserveOpeningReservationsAsync(CancellationToken ct, bool immediatePublish = false)
    {
        var now = _clock.UtcNow;
        var soon = now.AddMinutes(ReservationLimits.ReservedSoonWindowMinutes);
        var cutoff = now.AddMinutes(-await GraceMinutesAsync(ct));

        var opening = await _db.Reservations
            .Include(r => r.Table).ThenInclude(t => t!.Chairs)
            .Where(r => r.Status == ReservationStatus.Booked && r.StartTimeUtc <= soon && r.StartTimeUtc > cutoff && r.EndTimeUtc > now)
            .OrderBy(r => r.StartTimeUtc)
            .ToListAsync(ct);

        var published = new List<(Reservation Reservation, string TableCode, List<Chair> Chairs)>();
        foreach (var reservation in opening)
        {
            if (reservation.Table is not { IsActive: true } table)
            {
                continue;
            }

            var nums = reservation.GetChairNumbers();
            var changed = table.Chairs
                .Where(c => c.IsActive && c.Status == ChairStatus.Free && (nums.Count == 0 || nums.Contains(c.Number)))
                .ToList();
            foreach (var chair in changed)
            {
                chair.Reserve();
            }

            if (changed.Count > 0)
            {
                published.Add((reservation, table.Code, changed));
            }
        }

        if (published.Count == 0)
        {
            return 0;
        }

        await _db.SaveChangesAsync(ct);

        async Task PublishAsync()
        {
            foreach (var item in published)
            {
                await _tableEvents.PublishChairChangesAsync(item.Chairs, item.TableCode, reservationId: item.Reservation.Id);
            }
        }

        if (immediatePublish)
        {
            await PublishAsync();
        }
        else
        {
            _afterCommit.Enqueue(PublishAsync);
        }

        return published.Sum(p => p.Chairs.Count);
    }

    private async Task<int> GraceMinutesAsync(CancellationToken ct)
    {
        var settingVal = await _db.Settings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.ReservationGraceMinutes)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(ct);
        return int.TryParse(settingVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
            ? Math.Clamp(parsed, 0, 180)
            : DefaultGraceMinutes;
    }

    public async Task<int> ProcessOverdueReservationsAsync(CancellationToken ct, bool immediatePublish = false)
    {
        var graceMinutes = await GraceMinutesAsync(ct);

        var now = _clock.UtcNow;
        var cutoff = now.AddMinutes(-graceMinutes);

        var overdue = await _db.Reservations
            .Include(r => r.Table).ThenInclude(t => t!.Chairs)
            .Where(r => r.Status == ReservationStatus.Booked && r.StartTimeUtc <= cutoff)
            .ToListAsync(ct);

        if (overdue.Count == 0)
        {
            return 0;
        }

        var releasedEvents = new List<(Reservation Reservation, string TableCode, List<Chair> ReleasedChairs)>();
        foreach (var reservation in overdue)
        {
            reservation.AutoRelease(now);
            await ReservationChairRows.FollowStatusAsync(_db, reservation, ct);
            var nums = reservation.GetChairNumbers();
            var releasedChairs = new List<Chair>();
            if (reservation.Table is { } table)
            {
                var targets = table.Chairs
                    .Where(c => c.Status == ChairStatus.Reserved && (nums.Count == 0 || nums.Contains(c.Number)))
                    .ToList();
                foreach (var chair in targets)
                {
                    chair.Release();
                    releasedChairs.Add(chair);
                }
            }

            var auditPayload = new { reservation.Id, Table = reservation.Table?.Code, GraceMinutes = graceMinutes, ReleasedAtUtc = now };
            if (immediatePublish)
            {
                _auditService.Record(AuditActions.ReservationAutoReleased, nameof(Reservation), reservation.Id.ToString(CultureInfo.InvariantCulture), null, auditPayload);
            }
            else
            {
                _audit.Add(AuditActions.ReservationAutoReleased, nameof(Reservation), reservation.Id.ToString(CultureInfo.InvariantCulture), newValues: auditPayload);
            }
            releasedEvents.Add((reservation, reservation.Table?.Code ?? string.Empty, releasedChairs));
        }

        await _db.SaveChangesAsync(ct);

        async Task PublishAsync()
        {
            foreach (var item in releasedEvents)
            {
                await _reservationEvents.PublishChangedAsync(item.Reservation, item.TableCode);
                if (item.ReleasedChairs.Count > 0)
                {
                    await _tableEvents.PublishChairChangesAsync(item.ReleasedChairs, item.TableCode);
                }
            }
        }

        if (immediatePublish)
        {
            await PublishAsync();
        }
        else
        {
            _afterCommit.Enqueue(PublishAsync);
        }

        return overdue.Count;
    }
}
