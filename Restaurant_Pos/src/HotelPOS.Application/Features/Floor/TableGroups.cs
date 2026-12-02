using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor;

// The application side of table groups (Phase 5): finds, opens, extends and closes the group of a primary table and keeps the older
// columns (Tables.MergedIntoTableId, TableJoins) in step. The rules themselves live in TableGroup; this only supplies what the
// domain cannot see (reservations, the primary table orders) and the persistence.
internal sealed class TableGroups
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public TableGroups(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public static AppError ToError(DomainException ex) => new(ex.Code, ex.Message);

    // What the group looked like at one moment, for the event that tells the terminals (taken before a close empties it).
    public static GroupSnapshot SnapshotOf(TableGroup group) => new(
        group.Id,
        group.PrimaryTableId,
        group.PrimaryTable?.Code ?? string.Empty,
        group.ActiveTableIds.OrderBy(id => id).ToList(),
        group.ActiveMembers.Where(m => m.Table is not null).Select(m => m.Table!.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList());

    // Tracked, with its members and their tables, so a change to the group reaches the table rows too.
    public Task<TableGroup?> FindByPrimaryAsync(int primaryTableId, CancellationToken cancellationToken) =>
        _db.TableGroups
            .Include(g => g.Members).ThenInclude(m => m.Table).ThenInclude(t => t!.Chairs)
            .Include(g => g.PrimaryTable)
            .Include(g => g.PrimaryOrder)
            .FirstOrDefaultAsync(g => g.PrimaryTableId == primaryTableId && g.Status == TableGroupStatus.Active, cancellationToken);

    // The group a table belongs to, whether as primary or as companion.
    public async Task<TableGroup?> FindByMemberAsync(int tableId, CancellationToken cancellationToken)
    {
        var groupId = await _db.TableGroupMembers.AsNoTracking()
            .Where(m => m.TableId == tableId && m.LeftAtUtc == null)
            .Select(m => (int?)m.TableGroupId)
            .FirstOrDefaultAsync(cancellationToken);
        if (groupId is null)
        {
            return null;
        }

        return await _db.TableGroups
            .Include(g => g.Members).ThenInclude(m => m.Table).ThenInclude(t => t!.Chairs)
            .Include(g => g.PrimaryTable)
            .Include(g => g.PrimaryOrder)
            .FirstOrDefaultAsync(g => g.Id == groupId, cancellationToken);
    }

    // Opens the primary's group when it has none and joins every companion table (rules: TableGroup.Join). Adds nothing to the
    // database until the caller saves. Several active orders on the primary are several bills: they must be combined first.
    public async Task<Result<TableGroup>> JoinAsync(Table primary, IReadOnlyCollection<Table> companions, bool overrideReservation, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var group = await FindByPrimaryAsync(primary.Id, cancellationToken);
        var isNew = group is null;
        var before = group?.ActiveTableIds.Count ?? 0;
        try
        {
            var activeOrders = await _db.Orders
                .Where(o => o.TableId == primary.Id && o.Status != OrderStatus.Paid && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)
                .ToListAsync(cancellationToken);
            if (activeOrders.Count > 1)
            {
                return new AppError(ErrorCodes.TableGroupHasSeparateOrder,
                    $"Table {primary.Code} has {activeOrders.Count} separate bills. Combine them into one order before adding tables.");
            }

            group ??= TableGroup.Open(primary, now);
            foreach (var companion in companions)
            {
                group.Join(companion, now, await HasBookingSoonAsync(companion.Id, now, cancellationToken), overrideReservation);
            }

            if (activeOrders.Count == 1 && group.PrimaryOrderId is null && group.PrimaryOrder is null)
            {
                group.AttachOrder(activeOrders[0]);
            }
        }
        catch (DomainException ex)
        {
            return ToError(ex);
        }

        if (isNew)
        {
            _db.TableGroups.Add(group!);
        }

        if (isNew || group!.ActiveTableIds.Count != before)
        {
            await SyncJoinRowAsync(primary, group!, now, cancellationToken);
        }

        return group!;
    }

    // A Booked reservation of the table that starts inside the "reserved soon" window and has not ended.
    private Task<bool> HasBookingSoonAsync(int tableId, DateTime now, CancellationToken cancellationToken) =>
        _db.Reservations.AsNoTracking().AnyAsync(r => r.TableId == tableId && r.Status == ReservationStatus.Booked
            && r.StartTimeUtc <= now.AddMinutes(ReservationLimits.ReservedSoonWindowMinutes) && r.EndTimeUtc > now, cancellationToken);

    // The party left (or the extra tables are no longer needed): the group ends and each companion is its own table again (BD-03).
    // Returns the companions that were freed. Without a group row (data older than Phase 5) the legacy pointers are used.
    public async Task<ClosedGroup> CloseAsync(Table primary, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var freed = new List<Table>();
        var group = await FindByPrimaryAsync(primary.Id, cancellationToken);
        GroupSnapshot? snapshot = null;
        if (group is not null)
        {
            snapshot = SnapshotOf(group);
            freed.AddRange(group.ActiveMembers.Where(m => !m.IsPrimary && m.Table is not null).Select(m => m.Table!));
            group.Close(now);
        }

        var stragglers = await _db.Tables.Include(t => t.MergedInto)
            .Where(t => t.MergedIntoTableId == primary.Id)
            .ToListAsync(cancellationToken);
        foreach (var companion in stragglers)
        {
            if (companion.IsMerged)
            {
                companion.Unmerge();
            }

            if (!freed.Contains(companion))
            {
                freed.Add(companion);
            }
        }

        var joins = await _db.TableJoins.Where(j => j.IsActive && j.PrimaryTableId == primary.Id).ToListAsync(cancellationToken);
        joins.ForEach(j => j.Unjoin(now));
        return new ClosedGroup(snapshot, freed);
    }

    // The old join row mirrors the group while older readers exist: one active row per primary listing all its tables.
    public async Task SyncJoinRowAsync(Table primary, TableGroup group, DateTime now, CancellationToken cancellationToken)
    {
        var ids = group.ActiveTableIds.Distinct().OrderBy(id => id).ToList();
        var existing = await _db.TableJoins.Where(j => j.IsActive && j.PrimaryTableId == primary.Id).ToListAsync(cancellationToken);
        existing.ForEach(j => j.Unjoin(now));
        if (ids.Count >= 2)
        {
            _db.TableJoins.Add(new TableJoin(primary.Id, group.PrimaryOrderId, ids, now));
        }
    }
}

internal sealed record GroupSnapshot(int GroupId, int PrimaryTableId, string PrimaryTableCode, IReadOnlyList<int> TableIds, IReadOnlyList<string> TableCodes);

// What CloseAsync did: the group as it was (null for tables merged before groups existed) and the companion tables it freed.
internal sealed record ClosedGroup(GroupSnapshot? Snapshot, List<Table> Freed);
