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

    // chairIds may name chairs of any table of the order group; chairNumbers (the old way) always mean the own table of the order; chairRefs
    // ("T02", 1) name a chair by its table and may be any table of the group (MT4). A chair of a table outside the group is refused.
    public async Task<Result<List<Chair>>> ResolveAndOccupyAsync(
        Order order,
        Table table,
        IReadOnlyCollection<int> chairIds,
        IReadOnlyCollection<int> chairNumbers,
        string? waiterName,
        CancellationToken cancellationToken,
        int? reservationId = null,
        IReadOnlyCollection<ChairRef>? chairRefs = null)
    {
        chairRefs ??= Array.Empty<ChairRef>();
        if (chairIds.Count == 0 && chairNumbers.Count == 0 && chairRefs.Count == 0)
        {
            return new List<Chair>();
        }

        // Idempotent inside the command's transaction: callers take it before they first read the table, so the chairs below are fresh.
        // Only the table of the order is locked: joining and unjoining lock their tables in id order and never wait on a seating, so no deadlock.
        await _db.LockTableAsync(table.Id, cancellationToken);

        // The tables a chair may come from: this one and the tables joined to it.
        var codeByTable = new Dictionary<int, string> { [table.Id] = table.Code };
        foreach (var member in await _db.Tables.AsNoTracking().Where(t => t.MergedIntoTableId == table.Id).Select(t => new { t.Id, t.Code }).ToListAsync(cancellationToken))
        {
            codeByTable[member.Id] = member.Code;
        }

        var scopeIds = codeByTable.Keys.ToList();
        var tableChairs = await _db.Chairs
            .Where(c => scopeIds.Contains(c.TableId) && c.IsActive)
            .OrderBy(c => c.TableId).ThenBy(c => c.Number)
            .ToListAsync(cancellationToken);
        string CodeOf(Chair c) => codeByTable.GetValueOrDefault(c.TableId, table.Code);

        var selected = new List<Chair>();
        foreach (var id in chairIds.Distinct())
        {
            var found = tableChairs.FirstOrDefault(c => c.Id == id);
            if (found is null)
            {
                return AppErrors.Validation("chairIds", scopeIds.Count > 1
                    ? $"Chair {id} does not belong to table {table.Code} or the tables joined to it."
                    : $"Chair {id} does not belong to table {table.Code}.");
            }
            if (!selected.Contains(found))
            {
                selected.Add(found);
            }
        }

        foreach (var num in chairNumbers.Distinct().OrderBy(n => n))
        {
            var found = tableChairs.FirstOrDefault(c => c.TableId == table.Id && c.Number == num);
            if (found is null)
            {
                return AppErrors.Validation("chairNumbers", $"Table {table.Code} does not have chair {num}.");
            }
            if (!selected.Contains(found))
            {
                selected.Add(found);
            }
        }

        foreach (var reference in chairRefs.Distinct())
        {
            var owner = codeByTable.Where(kv => string.Equals(kv.Value, reference.TableCode?.Trim(), StringComparison.OrdinalIgnoreCase)).Select(kv => (int?)kv.Key).FirstOrDefault();
            if (owner is null)
            {
                return AppErrors.Validation("chairRefs", $"Table {reference.TableCode} is not part of table {table.Code} or the tables joined to it.");
            }

            var found = tableChairs.FirstOrDefault(c => c.TableId == owner && c.Number == reference.ChairNumber);
            if (found is null)
            {
                return AppErrors.Validation("chairRefs", $"Table {codeByTable[owner.Value]} does not have chair {reference.ChairNumber}.");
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
            return AppErrors.BusinessRule($"Chair {ChairDto.LabelFor(CodeOf(cleaning), cleaning.Number)} is being cleaned. Choose another chair.");
        }

        var reservedChairs = selected.Where(c => c.Status == ChairStatus.Reserved).ToList();
        if (reservedChairs.Count > 0)
        {
            var bookings = await _db.Reservations.AsNoTracking()
                .Where(r => scopeIds.Contains(r.TableId) && (r.Status == ReservationStatus.Booked || r.Status == ReservationStatus.Seated))
                .ToListAsync(cancellationToken);
            foreach (var chair in reservedChairs)
            {
                var holder = bookings.FirstOrDefault(r => r.TableId == chair.TableId && r.GetChairNumbers().Contains(chair.Number));
                if (holder is null || holder.Id != reservationId)
                {
                    var who = holder is null ? string.Empty : $" for {holder.CustomerName}";
                    return AppErrors.BusinessRule($"Chair {ChairDto.LabelFor(CodeOf(chair), chair.Number)} is reserved{who}. Choose another chair.");
                }
            }
        }

        var selectedIds = selected.Select(c => c.Id).ToList();
        var activeLinks = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && selectedIds.Contains(oc.ChairId) && oc.OrderId != order.Id)
            .Join(_db.Orders.AsNoTracking(), oc => oc.OrderId, o => o.Id, (oc, o) => new { oc.ChairId, o.BillLetter })
            .ToListAsync(cancellationToken);

        // A chair that is in use without a group of its own (or one of the own links of this order still unsaved) also blocks.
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
            return AppErrors.ChairConflict(ConflictOf(codeByTable, selected.Where(c => taken.Contains(c.Id)), held));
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

        // One event per table, naming the table the chairs sit on.
        foreach (var onTable in selected.GroupBy(c => c.TableId))
        {
            var chairsOnTable = onTable.ToList();
            var code = codeByTable.GetValueOrDefault(onTable.Key, table.Code);
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(chairsOnTable, code, order.Id, order.OrderNumber, waiterName, billLetter: order.BillLetter));
        }

        return selected;
    }

    // BD-02: an unsent draft holds its chairs for Floor.DraftHoldMinutes after its last change. Call after every change to a draft
    // (create, items, details, chairs) and when it is sent. A sent order holds its chairs for good (the hold is cleared).
    // startHold: begin a hold on a draft that has none yet (an empty draft that locks chairs, the Android "lock" flow). Without it a
    // draft only holds once it has dishes or already holds, so a party seated by SeatParty (not ordered yet) is never "abandoned".
    public async Task RefreshDraftHoldAsync(Order order, bool startHold, CancellationToken cancellationToken)
    {
        var links = order.OrderChairs.Where(oc => oc.IsActive).ToList();
        if (links.Count == 0)
        {
            return;
        }

        if (order.Status != OrderStatus.Draft)
        {
            links.ForEach(l => l.SetHold(null));
            return;
        }

        if (!startHold && order.ActiveItems.Count() == 0 && links.All(l => l.HoldExpiresAtUtc is null))
        {
            return;
        }

        var minutes = Math.Clamp(await _db.IntSettingAsync(SettingKeys.FloorDraftHoldMinutes, 20, cancellationToken), 1, 1440);
        var until = _clock.UtcNow.AddMinutes(minutes);
        links.ForEach(l => l.SetHold(until));
    }

    // A draft whose hold ran out (it kept its dishes but gave its chairs up) is sent: it takes chairs again, the ones it had if they
    // are still free, else the lowest free ones, or is refused naming the clash. It also gets a bill letter again.
    public async Task<Result<List<Chair>>> ReacquireChairsAsync(Order order, Table table, string? waiterName, CancellationToken cancellationToken)
    {
        // Only a draft that gave chairs up through the hold expiry takes them again; a draft that never had chairs is left as it is.
        if (order.OrderChairs.Any(oc => oc.IsActive) || !order.OrderChairs.Any(oc => oc.ReleaseReason == ChairReleaseReason.Expired))
        {
            return new List<Chair>();
        }

        var tableChairs = await _db.Chairs.Where(c => c.TableId == table.Id).OrderBy(c => c.Number).ToListAsync(cancellationToken);
        var lastRelease = order.OrderChairs.Where(oc => oc.ReleaseReason == ChairReleaseReason.Expired).Select(oc => oc.ReleasedAtUtc).DefaultIfEmpty().Max();
        var previous = order.OrderChairs
            .Where(oc => oc.ReleaseReason == ChairReleaseReason.Expired && oc.ReleasedAtUtc == lastRelease)
            .Select(oc => oc.ChairId)
            .ToList();
        var ids = previous.Count > 0 && previous.All(id => tableChairs.Any(c => c.Id == id && c.IsActive && c.Status == ChairStatus.Free))
            ? previous
            : null;
        if (ids is null)
        {
            var free = tableChairs.Where(c => c.IsActive && c.Status == ChairStatus.Free).OrderBy(c => c.Number).Select(c => c.Id).ToList();
            var needed = Math.Max(previous.Count, 1);
            if (free.Count < needed)
            {
                return AppErrors.NotEnoughChairs(table.Code, free.Count, needed);
            }

            ids = free.Take(needed).ToList();
        }

        var occupied = await ResolveAndOccupyAsync(order, table, ids, Array.Empty<int>(), waiterName, cancellationToken);
        if (occupied.IsFailure)
        {
            return occupied;
        }

        if (order.BillLetter is null)
        {
            var used = await _db.Orders.AsNoTracking()
                .Where(o => o.TableId == table.Id && o.Id != order.Id && o.BillLetter != null
                    && o.Status != OrderStatus.Paid && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
                .Select(o => o.BillLetter)
                .ToListAsync(cancellationToken);
            order.SetBillLetter(BillLetterHelper.FirstAvailableLetter(table.Capacity, used));
        }

        return occupied;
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

    // A party on joined tables takes the lowest free chairs of the primary table first, then of each joined table in turn, one per guest;
    // fewer free chairs than guests is refused (MT1).
    public Result<List<int>> AllocateGroupChairs(IReadOnlyList<Table> tablesInOrder, int guestCount)
    {
        var free = tablesInOrder
            .SelectMany(t => t.Chairs.Where(c => c.IsActive && c.Status == ChairStatus.Free).OrderBy(c => c.Number))
            .ToList();
        if (tablesInOrder.All(t => t.Chairs.Count == 0))
        {
            return new List<int>();
        }

        if (free.Count < guestCount)
        {
            return AppErrors.NotEnoughChairs(string.Join("+", tablesInOrder.Select(t => t.Code)), free.Count, guestCount);
        }

        return free.Take(guestCount).Select(c => c.Id).ToList();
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

    // The chairs of a group may sit on several tables: the labels carry each chair own table; TableCode is the first one (clients name all of them from the labels).
    internal static ChairConflictDto ConflictOf(IReadOnlyDictionary<int, string> codeByTable, IEnumerable<Chair> chairs, string? heldByBillLetter)
    {
        var list = chairs.OrderBy(c => c.TableId).ThenBy(c => c.Number).ToList();
        string CodeOf(Chair c) => codeByTable.GetValueOrDefault(c.TableId, string.Empty);
        return new ChairConflictDto
        {
            TableCode = list.Count > 0 ? CodeOf(list[0]) : string.Empty,
            ChairNumbers = list.Select(c => c.Number).ToList(),
            ChairLabels = list.Select(c => ChairDto.LabelFor(CodeOf(c), c.Number)).ToList(),
            HeldByBillLetter = heldByBillLetter,
        };
    }

    // A save failed on IX_OrderChairs_ChairId_Active (the real double-allocation guard) although the seating was checked:
    // read again who holds the chairs that were asked for, so the loser is told which one went (FLR-022). Call after the
    // change tracker was cleared.
    public async Task<AppError> ConflictAfterRaceAsync(int tableId, IReadOnlyCollection<int> chairIds, IReadOnlyCollection<int> chairNumbers, CancellationToken cancellationToken)
    {
        var tableCode = await _db.Tables.AsNoTracking().Where(t => t.Id == tableId).Select(t => t.Code).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;
        var requested = await _db.Chairs.AsNoTracking().Include(c => c.Table)
            .Where(c => chairIds.Contains(c.Id) || (c.TableId == tableId && chairNumbers.Contains(c.Number)))
            .ToListAsync(cancellationToken);
        var requestedIds = requested.Select(c => c.Id).ToList();
        var holders = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && requestedIds.Contains(oc.ChairId))
            .Join(_db.Orders.AsNoTracking(), oc => oc.OrderId, o => o.Id, (oc, o) => new { oc.ChairId, o.BillLetter })
            .ToListAsync(cancellationToken);
        var taken = holders.Count == 0 ? requested : requested.Where(c => holders.Any(h => h.ChairId == c.Id)).ToList();
        var codes = taken.Where(c => c.Table is not null).ToDictionary(c => c.TableId, c => c.Table!.Code);
        codes.TryAdd(tableId, tableCode);
        return AppErrors.ChairConflict(ConflictOf(codes, taken, holders.FirstOrDefault()?.BillLetter));
    }

    // One ChairStatusChanged per chair, naming the table the chair sits on (a joined group has chairs on several tables).
    private async Task QueueChairEventsAsync(IReadOnlyCollection<Chair> chairs, Table table, CancellationToken cancellationToken, int? orderId = null, int? orderNumber = null, string? billLetter = null)
    {
        var codes = new Dictionary<int, string> { [table.Id] = table.Code };
        var otherIds = chairs.Select(c => c.TableId).Where(id => id != table.Id).Distinct().ToList();
        if (otherIds.Count > 0)
        {
            foreach (var other in await _db.Tables.AsNoTracking().Where(t => otherIds.Contains(t.Id)).Select(t => new { t.Id, t.Code }).ToListAsync(cancellationToken))
            {
                codes[other.Id] = other.Code;
            }
        }

        foreach (var onTable in chairs.GroupBy(c => c.TableId))
        {
            var list = onTable.ToList();
            var code = codes.GetValueOrDefault(onTable.Key, table.Code);
            _afterCommit.Enqueue(() => _tableEvents.PublishChairChangesAsync(list, code, orderId, orderNumber, billLetter: billLetter));
        }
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
            await QueueChairEventsAsync(updated, table, cancellationToken, order.Id, order.OrderNumber);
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
            await QueueChairEventsAsync(updated, table, cancellationToken, order.Id, order.OrderNumber);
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

        await RecomputeOtherTablesAsync(releasedChairs, table, merges, cancellationToken);
        if (releasedChairs.Count > 0 && table is not null)
        {
            await QueueChairEventsAsync(releasedChairs, table, cancellationToken, billLetter: order.BillLetter);
        }
    }

    // Changes the chairs of one group by diffing the sets in memory (FLR-003, FLR-011): chairs in both lists stay, the rest of
    // Remove is released with the reason, the rest of Add is taken (named conflicts like seating). The group keeps at least one chair.
    // The caller has locked the table before loading the order and checked ownership and the row version.
    public async Task<Result<ChairChange>> ChangeChairsAsync(
        Order order,
        Table table,
        IReadOnlyCollection<int> addChairIds,
        IReadOnlyCollection<int> removeChairIds,
        ChairReleaseReason reason,
        string? waiterName,
        TableMerges merges,
        CancellationToken cancellationToken)
    {
        var active = order.OrderChairs.Where(oc => oc.IsActive).ToList();
        var keep = addChairIds.Intersect(removeChairIds).ToHashSet();
        var remove = removeChairIds.Except(keep).Distinct().ToList();
        var add = addChairIds.Except(keep).Except(active.Select(oc => oc.ChairId)).Distinct().ToList();

        var notMine = remove.FirstOrDefault(id => active.All(oc => oc.ChairId != id));
        if (notMine != 0)
        {
            return AppErrors.Validation("removeChairIds", $"Chair {notMine} is not one of this group's chairs.");
        }

        if (active.Count - remove.Count + add.Count < 1)
        {
            return AppErrors.BusinessRule("A group keeps at least one chair. Cancel the order, or mark the group as departed once it has paid.");
        }

        if (add.Count == 0 && remove.Count == 0)
        {
            return new ChairChange(new List<Chair>(), new List<Chair>());
        }

        var taken = new List<Chair>();
        if (add.Count > 0)
        {
            var occupy = await ResolveAndOccupyAsync(order, table, add, Array.Empty<int>(), waiterName, cancellationToken);
            if (occupy.IsFailure)
            {
                return occupy.Error!;
            }

            taken = occupy.Value;
        }

        var cleaningRequired = reason == ChairReleaseReason.Left && await _db.BoolSettingAsync(SettingKeys.FloorCleaningRequired, false, cancellationToken);
        var now = _clock.UtcNow;
        var released = new List<Chair>();
        foreach (var link in active.Where(oc => remove.Contains(oc.ChairId)))
        {
            link.Release(now, reason);
            if (link.Chair is null)
            {
                continue;
            }

            // The guest got up from an occupied chair: free it, then have it wiped when the restaurant wants that.
            link.Chair.Release();
            if (cleaningRequired)
            {
                link.Chair.MarkCleaning();
            }

            released.Add(link.Chair);
        }

        // A guest who leaves early takes his place out of the party; changing seats does not change the party size.
        if (reason == ChairReleaseReason.Left && released.Count > 0)
        {
            order.UpdateDetails(Math.Max(1, order.GuestCount - released.Count), order.Notes);
        }

        await RefreshDraftHoldAsync(order, startHold: false, cancellationToken);
        await RecomputeAndFreeCompanionsAsync(table, keepSeated: false, merges, cancellationToken);
        if (released.Count > 0)
        {
            await QueueChairEventsAsync(released, table, cancellationToken, billLetter: order.BillLetter);
        }

        return new ChairChange(taken, released);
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
            await QueueChairEventsAsync(updated, table, cancellationToken, billLetter: order.BillLetter);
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
            await QueueChairEventsAsync(left, table, cancellationToken, billLetter: order.BillLetter);
            _afterCommit.Enqueue(() => _tableEvents.PublishGroupDepartedAsync(order.Id, table, left));
        }

        await RecomputeOtherTablesAsync(left, table, merges, cancellationToken);
        return left;
    }

    // Owner decision 2026-12-05 (counter combine): a combined group can hold chairs on a table that is not joined to its own (the counter
    // combined two tables' bills and the guests stayed where they were). When those chairs are freed that table is judged again as well,
    // so it is not left showing a party that has gone. Companions of a joined table are handled by their primary (MergedIntoTableId set).
    private async Task RecomputeOtherTablesAsync(IReadOnlyCollection<Chair> chairs, Table? table, TableMerges merges, CancellationToken cancellationToken)
    {
        var otherIds = chairs.Select(c => c.TableId).Where(id => id != table?.Id).Distinct().ToList();
        if (otherIds.Count == 0)
        {
            return;
        }

        foreach (var other in await _db.Tables.Where(t => otherIds.Contains(t.Id) && t.MergedIntoTableId == null).ToListAsync(cancellationToken))
        {
            await RecomputeAndFreeCompanionsAsync(other, keepSeated: false, merges, cancellationToken);
            _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(other));
        }
    }

    // Cleaning chairs become Free once someone has wiped them; the table follows (Cleaning -> Available).
    public async Task<Result<List<Chair>>> MarkChairsCleanAsync(Table table, IReadOnlyCollection<int> chairIds, TableMerges merges, CancellationToken cancellationToken)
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

        // A joined table has no status of its own to recompute: the group is judged on its primary table, and it ends once the chairs of
        // every table of the party are wiped (BD-03).
        var judged = table;
        if (table.MergedIntoTableId is { } primaryId)
        {
            judged = await _db.Tables.FirstOrDefaultAsync(t => t.Id == primaryId, cancellationToken) ?? table;
        }

        await RecomputeAndFreeCompanionsAsync(judged, keepSeated: false, merges, cancellationToken);
        await QueueChairEventsAsync(chairs, table, cancellationToken);
        return chairs;
    }

    public async Task RecomputeAndFreeCompanionsAsync(Table table, bool keepSeated, TableMerges merges, CancellationToken cancellationToken)
    {
        // The order is already Paid, Cancelled or moved in memory, so the groups left on the table decide what it shows (FLR-013).
        await _occupancy.RecomputeAsync(table, cancellationToken, keepSeated);
        // BD-03 / FLR-006: the group ends when its party is gone, joined by the old join command or not.
        await merges.ReleaseCompanionsAsync(table, cancellationToken);
    }
}

// The chairs a ChangeChairsAsync call took and released.
internal sealed record ChairChange(IReadOnlyList<Chair> Taken, IReadOnlyList<Chair> Released);
