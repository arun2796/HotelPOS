using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

internal sealed class ChairLifecycle
{
    private readonly IAppDbContext _db;
    private readonly TableOccupancyService _occupancy;
    private readonly IClock _clock;
    private readonly IAfterCommit _afterCommit;
    private readonly TableEvents _tableEvents;

    public ChairLifecycle(IAppDbContext db, IClock clock, IAfterCommit afterCommit, TableEvents tableEvents, TableOccupancyService occupancy)
    {
        _occupancy = occupancy;
        _db = db;
        _clock = clock;
        _afterCommit = afterCommit;
        _tableEvents = tableEvents;
    }

    public async Task<Result<List<Chair>>> ResolveAndOccupyAsync(
        Order order,
        Table table,
        IReadOnlyCollection<int> chairIds,
        IReadOnlyCollection<int> chairNumbers,
        string? waiterName,
        CancellationToken cancellationToken,
        int? reservationId = null)
    {
        if (chairIds.Count == 0 && chairNumbers.Count == 0)
        {
            return new List<Chair>();
        }

        // Idempotent inside the command's transaction: callers take it before they first read the table, so the chairs below are fresh.
        await _db.LockTableAsync(table.Id, cancellationToken);

        var tableChairs = await _db.Chairs
            .Where(c => c.TableId == table.Id)
            .OrderBy(c => c.Number)
            .ToListAsync(cancellationToken);

        var selected = new List<Chair>();
        foreach (var id in chairIds.Distinct())
        {
            var found = tableChairs.FirstOrDefault(c => c.Id == id);
            if (found is null)
            {
                return AppErrors.Validation("chairIds", $"Chair {id} does not belong to table {table.Code}.");
            }
            if (!selected.Contains(found))
            {
                selected.Add(found);
            }
        }

        foreach (var num in chairNumbers.Distinct().OrderBy(n => n))
        {
            var found = tableChairs.FirstOrDefault(c => c.Number == num);
            if (found is null)
            {
                return AppErrors.Validation("chairNumbers", $"Table {table.Code} does not have chair {num}.");
            }
            if (!selected.Contains(found))
            {
                selected.Add(found);
            }
        }

        // Chairs that are not simply free (FLR-017): a cleaning chair is never given out, and a reserved chair only to its own booking.
        var cleaning = selected.FirstOrDefault(c => c.Status == ChairStatus.Cleaning);
        if (cleaning is not null)
        {
            return AppErrors.BusinessRule($"Chair {ChairDto.LabelFor(table.Code, cleaning.Number)} is being cleaned. Choose another chair.");
        }

        var reservedChairs = selected.Where(c => c.Status == ChairStatus.Reserved).ToList();
        if (reservedChairs.Count > 0)
        {
            var bookings = await _db.Reservations.AsNoTracking()
                .Where(r => r.TableId == table.Id && (r.Status == ReservationStatus.Booked || r.Status == ReservationStatus.Seated))
                .ToListAsync(cancellationToken);
            foreach (var chair in reservedChairs)
            {
                var holder = bookings.FirstOrDefault(r => r.GetChairNumbers().Contains(chair.Number));
                if (holder is null || holder.Id != reservationId)
                {
                    var who = holder is null ? string.Empty : $" for {holder.CustomerName}";
                    return AppErrors.BusinessRule($"Chair {ChairDto.LabelFor(table.Code, chair.Number)} is reserved{who}. Choose another chair.");
                }
            }
        }

        var selectedIds = selected.Select(c => c.Id).ToList();
        var activeLinks = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && selectedIds.Contains(oc.ChairId) && oc.OrderId != order.Id)
            .Join(_db.Orders.AsNoTracking(), oc => oc.OrderId, o => o.Id, (oc, o) => new { oc.ChairId, o.BillLetter })
            .ToListAsync(cancellationToken);

        // A chair that is in use without a group of its own (or one of this order's own links still unsaved) also blocks.
        var blockedByStatus = selected
            .Where(c => c.IsInUse && !_db.OrderChairs.Local.Any(oc => oc.ChairId == c.Id && oc.OrderId == order.Id && oc.IsActive))
            .Select(c => c.Id)
            .Except(activeLinks.Select(l => l.ChairId))
            .ToList();
        if (blockedByStatus.Count > 0)
        {
            var ownedAlready = await _db.OrderChairs.AsNoTracking()
                .Where(oc => blockedByStatus.Contains(oc.ChairId) && oc.OrderId == order.Id && oc.IsActive)
                .Select(oc => oc.ChairId)
                .ToListAsync(cancellationToken);
            blockedByStatus = blockedByStatus.Except(ownedAlready).ToList();
        }

        var taken = activeLinks.Select(l => l.ChairId).Concat(blockedByStatus).Distinct().ToList();
        if (taken.Count > 0)
        {
            var held = activeLinks.FirstOrDefault()?.BillLetter;
            return AppErrors.ChairConflict(ConflictOf(table.Code, selected.Where(c => taken.Contains(c.Id)), held));
        }

        var now = _clock.UtcNow;
        foreach (var chair in selected)
        {
            chair.Occupy();
            var exists = await _db.OrderChairs.AnyAsync(oc => oc.ChairId == chair.Id && oc.OrderId == order.Id && oc.IsActive, cancellationToken);
            if (!exists)
            {
                var link = new OrderChair(order, chair, now);
                order.AttachOrderChair(link);
                _db.OrderChairs.Add(link);
            }
        }

        _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(selected, table.Code, order.Id, order.OrderNumber, waiterName, billLetter: order.BillLetter));
        return selected;
    }

    // A dine-in group that names no chairs gets the lowest-numbered free ones, one per guest (FLR-002). Chairs held by another
    // group, paid but still seated, reserved or being cleaned are not free. Fewer free chairs than guests is refused.
    // atLeastOne: a table that has companion tables merged into it seats the rest of the party there (Phase 5 gives them chairs).
    public Result<List<int>> AllocateFreeChairs(Table table, int guestCount, bool atLeastOne = false)
    {
        var free = table.Chairs.Where(c => c.IsActive && c.Status == ChairStatus.Free).OrderBy(c => c.Number).ToList();
        if (table.Chairs.Count == 0)
        {
            return new List<int>();
        }

        var needed = atLeastOne ? Math.Min(guestCount, Math.Max(free.Count, 1)) : guestCount;
        if (free.Count < needed || free.Count == 0)
        {
            return AppErrors.NotEnoughChairs(table.Code, free.Count, guestCount);
        }

        return free.Take(needed).Select(c => c.Id).ToList();
    }

    // FLR-020: an item tagged with a chair must be tagged with one of its own order's chairs.
    public static AppError? ItemChairError(IEnumerable<int?> itemChairIds, IReadOnlyCollection<int> orderChairIds)
    {
        var bad = itemChairIds.Where(id => id.HasValue).Select(id => id!.Value).FirstOrDefault(id => !orderChairIds.Contains(id));
        return bad == 0 ? null : AppErrors.Validation("items", "An item is assigned to a chair that does not belong to this order.");
    }

    internal static ChairConflictDto ConflictOf(string tableCode, IEnumerable<Chair> chairs, string? heldByBillLetter)
    {
        var list = chairs.OrderBy(c => c.Number).ToList();
        return new ChairConflictDto
        {
            TableCode = tableCode,
            ChairNumbers = list.Select(c => c.Number).ToList(),
            ChairLabels = list.Select(c => ChairDto.LabelFor(tableCode, c.Number)).ToList(),
            HeldByBillLetter = heldByBillLetter,
        };
    }

    // A save failed on IX_OrderChairs_ChairId_Active (the real double-allocation guard) although the seating was checked:
    // read again who holds the chairs that were asked for, so the loser is told which one went (FLR-022). Call after the
    // change tracker was cleared.
    public async Task<AppError> ConflictAfterRaceAsync(int tableId, IReadOnlyCollection<int> chairIds, IReadOnlyCollection<int> chairNumbers, CancellationToken cancellationToken)
    {
        var tableCode = await _db.Tables.AsNoTracking().Where(t => t.Id == tableId).Select(t => t.Code).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;
        var requested = await _db.Chairs.AsNoTracking()
            .Where(c => c.TableId == tableId && (chairIds.Contains(c.Id) || chairNumbers.Contains(c.Number)))
            .ToListAsync(cancellationToken);
        var requestedIds = requested.Select(c => c.Id).ToList();
        var holders = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && requestedIds.Contains(oc.ChairId))
            .Join(_db.Orders.AsNoTracking(), oc => oc.OrderId, o => o.Id, (oc, o) => new { oc.ChairId, o.BillLetter })
            .ToListAsync(cancellationToken);
        var taken = holders.Count == 0 ? requested : requested.Where(c => holders.Any(h => h.ChairId == c.Id)).ToList();
        return AppErrors.ChairConflict(ConflictOf(tableCode, taken, holders.FirstOrDefault()?.BillLetter));
    }

    public async Task MarkAwaitingBillAsync(Order order, Table? table, CancellationToken cancellationToken)
    {
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);

        var updated = new List<Chair>();
        foreach (var link in activeLinks)
        {
            if (link.Chair is not null && (link.Chair.Status == ChairStatus.Occupied || link.Chair.Status == ChairStatus.AwaitingBill))
            {
                link.Chair.MarkAwaitingBill();
                updated.Add(link.Chair);
            }
        }

        if (updated.Count > 0 && table is not null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(updated, table.Code, order.Id, order.OrderNumber));
        }
    }

    public async Task MarkOccupiedOnReopenAsync(Order order, Table? table, CancellationToken cancellationToken)
    {
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);

        var updated = new List<Chair>();
        foreach (var link in activeLinks)
        {
            if (link.Chair is not null && link.Chair.Status == ChairStatus.AwaitingBill)
            {
                link.Chair.ReturnToOccupied();
                updated.Add(link.Chair);
            }
        }

        if (updated.Count > 0 && table is not null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(updated, table.Code, order.Id, order.OrderNumber));
        }
    }

    public async Task ReleaseOrderChairsAsync(Order order, Table? table, bool keepGuestsSeated, TableMerges merges, CancellationToken cancellationToken, ChairReleaseReason reason = ChairReleaseReason.Cancelled)
    {
        var now = _clock.UtcNow;
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);

        var releasedChairs = new List<Chair>();
        foreach (var link in activeLinks)
        {
            link.Release(now, reason);
            if (link.Chair is not null)
            {
                link.Chair.Release();
                releasedChairs.Add(link.Chair);
            }
        }

        if (table is not null)
        {
            await RecomputeAndFreeCompanionsAsync(table, keepGuestsSeated, merges, cancellationToken);
        }

        if (releasedChairs.Count > 0 && table is not null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(releasedChairs, table.Code, billLetter: order.BillLetter));
        }
    }

    // Called when the group's bill is settled. With ReleaseChairsOn=Departure (BD-01, the default) the guests are still
    // sitting: their chairs become PaidSeated, the links stay active (still the double-allocation guard) and the group
    // leaves with MarkDepartedAsync. With Payment, or with no chairs at all, the chairs go free at once as before.
    public async Task MarkPaidAsync(Order order, Table? table, TableMerges merges, CancellationToken cancellationToken)
    {
        var releaseAtPayment = string.Equals(await _db.SettingAsync(SettingKeys.FloorReleaseChairsOn, cancellationToken), "Payment", StringComparison.OrdinalIgnoreCase);
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);
        if (releaseAtPayment || activeLinks.Count == 0)
        {
            await ReleaseOrderChairsAsync(order, table, keepGuestsSeated: false, merges, cancellationToken, ChairReleaseReason.Paid);
            return;
        }

        var updated = new List<Chair>();
        foreach (var link in activeLinks.Where(l => l.Chair is not null))
        {
            link.Chair!.MarkPaidSeated();
            updated.Add(link.Chair);
        }

        if (table is not null)
        {
            await _occupancy.RecomputeAsync(table, cancellationToken);
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(updated, table.Code, billLetter: order.BillLetter));
        }
    }

    // The paid group leaves (or its release time passed): only its own chairs are freed, or sent to Cleaning when the
    // restaurant wants them wiped first. Returns the chairs it freed; nothing to do for a group with no active chairs.
    public async Task<List<Chair>> MarkDepartedAsync(Order order, Table? table, TableMerges merges, CancellationToken cancellationToken)
    {
        var cleaningRequired = await _db.BoolSettingAsync(SettingKeys.FloorCleaningRequired, false, cancellationToken);
        var now = _clock.UtcNow;
        var activeLinks = await _db.OrderChairs
            .Include(oc => oc.Chair)
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .ToListAsync(cancellationToken);

        var left = new List<Chair>();
        foreach (var link in activeLinks)
        {
            link.Release(now, ChairReleaseReason.Departed);
            if (link.Chair is null)
            {
                continue;
            }

            if (cleaningRequired)
            {
                link.Chair.MarkCleaning();
            }
            else
            {
                link.Chair.Release();
            }

            left.Add(link.Chair);
        }

        if (table is not null && left.Count > 0)
        {
            await RecomputeAndFreeCompanionsAsync(table, keepSeated: false, merges, cancellationToken);
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(left, table.Code, billLetter: order.BillLetter));
            _afterCommit.Enqueue(() => _tableEvents.PublishGroupDepartedAsync(order.Id, table, left));
        }

        return left;
    }

    // Cleaning chairs become Free once someone has wiped them; the table follows (Cleaning -> Available).
    public async Task<Result<List<Chair>>> MarkChairsCleanAsync(Table table, IReadOnlyCollection<int> chairIds, CancellationToken cancellationToken)
    {
        var chairs = await _db.Chairs.Where(c => c.TableId == table.Id && chairIds.Contains(c.Id)).ToListAsync(cancellationToken);
        var missing = chairIds.Except(chairs.Select(c => c.Id)).FirstOrDefault();
        if (missing != 0)
        {
            return AppErrors.Validation("chairIds", $"Chair {missing} does not belong to table {table.Code}.");
        }

        var notCleaning = chairs.FirstOrDefault(c => c.Status != ChairStatus.Cleaning);
        if (notCleaning is not null)
        {
            return AppErrors.InvalidState($"Chair {table.Code}-C{notCleaning.Number} is {notCleaning.Status}, not being cleaned.");
        }

        foreach (var chair in chairs)
        {
            chair.MarkClean();
        }

        await _occupancy.RecomputeAsync(table, cancellationToken);
        _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(chairs, table.Code));
        return chairs;
    }

    private async Task RecomputeAndFreeCompanionsAsync(Table table, bool keepSeated, TableMerges merges, CancellationToken cancellationToken)
    {
        // The order is already Paid, Cancelled or moved in memory, so the groups left on the table decide what it shows (FLR-013).
        await _occupancy.RecomputeAsync(table, cancellationToken, keepSeated);
        if (table.Status == TableStatus.Available)
        {
            var hasActiveJoin = await _db.TableJoins.AnyAsync(j => j.IsActive && j.PrimaryTableId == table.Id, cancellationToken);
            if (!hasActiveJoin)
            {
                await merges.ReleaseCompanionsAsync(table, cancellationToken);
            }
        }
    }
}
