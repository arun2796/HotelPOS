using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Commands;

// The one way tables are joined (MT9): ten guests on T01 + T02 are one party with one order. Merge ("add a table to a seated party"),
// Join and the old routes are adapters over this command. Every rule is TableGroup's; this command locks the tables it touches
// (in id order, so two terminals cannot deadlock), reads what the domain cannot see (bookings) and saves.
// OverrideReservation lets a manager (tables.manage) join a table that has a booking starting soon.
public sealed record JoinTablesToGroupCommand(int PrimaryTableId, IReadOnlyList<int> TableIds, bool OverrideReservation = false)
    : ICommand<TableGroupDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.TablesOperate;
}

internal sealed class JoinTablesToGroupHandler : ICommandHandler<JoinTablesToGroupCommand, TableGroupDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ICurrentUser _user;
    private readonly TableEvents _events;
    private readonly TableGroups _groups;

    public JoinTablesToGroupHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, ICurrentUser user, TableEvents events, TableGroups groups)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _user = user;
        _events = events;
        _groups = groups;
    }

    public async Task<Result<TableGroupDto>> Handle(JoinTablesToGroupCommand command, CancellationToken cancellationToken)
    {
        var companionIds = command.TableIds.Where(id => id != command.PrimaryTableId).Distinct().ToList();
        if (companionIds.Count == 0)
        {
            return AppErrors.Validation("tableIds", "Choose at least one companion table distinct from the primary table.");
        }

        if (command.OverrideReservation && !_user.HasPermission(Permissions.TablesManage))
        {
            return AppErrors.Forbidden("Only a manager can join a table that has a booking starting soon.");
        }

        // FLR-014: lock every table involved, lowest id first, before anything is read. A second terminal joining the same table waits
        // here, then sees the committed group and is told the table has other guests.
        foreach (var id in companionIds.Append(command.PrimaryTableId).Distinct().OrderBy(id => id))
        {
            await _db.LockTableAsync(id, cancellationToken);
        }

        var primary = await _db.Tables
            .Include(t => t.Section).Include(t => t.MergedTables).Include(t => t.Chairs).Include(t => t.MergedInto)
            .FirstOrDefaultAsync(t => t.Id == command.PrimaryTableId, cancellationToken);
        if (primary is null)
        {
            return AppErrors.NotFound("Table", command.PrimaryTableId);
        }

        var companions = await _db.Tables
            .Include(t => t.Section).Include(t => t.MergedTables).Include(t => t.Chairs).Include(t => t.MergedInto)
            .Where(t => companionIds.Contains(t.Id))
            .ToListAsync(cancellationToken);
        var missing = companionIds.FirstOrDefault(id => companions.All(c => c.Id != id));
        if (missing != 0)
        {
            return AppErrors.NotFound("Table", missing);
        }

        var joined = await _groups.JoinAsync(primary, companions.OrderBy(c => c.Id).ToList(), command.OverrideReservation, cancellationToken);
        if (joined.IsFailure)
        {
            return joined.Error!;
        }

        var group = joined.Value;
        _audit.Add(AuditActions.TablesJoined, nameof(TableGroup), primary.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { Primary = primary.Code, Companions = companions.Select(c => c.Code).ToList(), command.OverrideReservation });
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("IX_TableGroupMembers_TableId_Active", StringComparison.OrdinalIgnoreCase) == true
            || ex.InnerException?.Message.Contains("IX_TableGroups_PrimaryTableId_Active", StringComparison.OrdinalIgnoreCase) == true)
        {
            _db.ChangeTracker.Clear();
            return new AppError(ErrorCodes.TableHasOtherGuests, "A table was just joined to another party. The latest tables have been loaded.");
        }

        var snapshot = TableGroups.SnapshotOf(group);
        _afterCommit.Enqueue(async () =>
        {
            await _events.PublishGroupChangedAsync(snapshot, active: true);
            await _events.PublishTableJoinedAsync(primary.Id, primary.Code, primary.CurrentOrderId, snapshot.TableIds, snapshot.TableCodes, joined: true);
            await _events.PublishStatusAsync(primary);
            foreach (var companion in companions)
            {
                await _events.PublishStatusAsync(companion);
            }
        });

        return ToDto(group, snapshot);
    }

    internal static TableGroupDto ToDto(TableGroup group, GroupSnapshot snapshot) => new()
    {
        Id = group.Id,
        PrimaryTableId = snapshot.PrimaryTableId,
        PrimaryTableCode = snapshot.PrimaryTableCode,
        PrimaryOrderId = group.PrimaryOrderId,
        TableIds = snapshot.TableIds,
        TableCodes = snapshot.TableCodes,
        IsActive = group.Status == HotelPOS.Contracts.Enums.TableGroupStatus.Active,
        OpenedAtUtc = group.OpenedAtUtc,
    };
}

// Takes one companion table out of its group (a join made by mistake, an extra table no longer needed). Refused while guests sit on
// its chairs (MT8: move or release them first), for the primary table (the group ends with its party) and for a free table.
// The last companion leaving ends the group.
public sealed record RemoveTableFromGroupCommand(int TableId) : ICommand<TableDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.TablesOperate;
}

internal sealed class RemoveTableFromGroupHandler : ICommandHandler<RemoveTableFromGroupCommand, TableDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly FloorTables _tables;
    private readonly TableEvents _events;
    private readonly TableGroups _groups;

    public RemoveTableFromGroupHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, IClock clock, FloorTables tables, TableEvents events, TableGroups groups)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _tables = tables;
        _events = events;
        _groups = groups;
    }

    public async Task<Result<TableDto>> Handle(RemoveTableFromGroupCommand command, CancellationToken cancellationToken)
    {
        var groupPrimary = await _db.TableGroupMembers.AsNoTracking()
            .Where(m => m.TableId == command.TableId && m.LeftAtUtc == null)
            .Select(m => (int?)m.Group!.PrimaryTableId)
            .FirstOrDefaultAsync(cancellationToken);
        foreach (var id in new[] { command.TableId, groupPrimary ?? command.TableId }.Distinct().OrderBy(id => id))
        {
            await _db.LockTableAsync(id, cancellationToken);
        }

        var table = await _tables.LoadAsync(command.TableId, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", command.TableId);
        }

        var group = await _groups.FindByMemberAsync(command.TableId, cancellationToken);
        var primary = group?.PrimaryTable ?? table.MergedInto;
        var now = _clock.UtcNow;
        GroupSnapshot? before = null;
        if (group is not null)
        {
            before = TableGroups.SnapshotOf(group);
            try
            {
                group.Remove(table, table.HasOccupiedChairs, now);
            }
            catch (DomainException ex)
            {
                return TableGroups.ToError(ex);
            }

            if (group.ActiveMembers.Count() == 1)
            {
                group.Close(now);
            }

            if (primary is not null)
            {
                await _groups.SyncJoinRowAsync(primary, group, now, cancellationToken);
            }
        }
        else if (table.IsMerged)
        {
            // Merged before groups existed: only the old pointer is there.
            primary = table.MergedInto;
            table.Unmerge();
        }
        else
        {
            return AppErrors.BusinessRule($"Table {table.Code} is not merged with another table.");
        }

        _audit.Add(AuditActions.TableUnmerged, nameof(Table), table.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { Primary = primary?.Code, Companion = table.Code });
        var saved = await _tables.SaveAsync(table, table.Section!.Name, publish: true, cancellationToken);
        if (saved.IsFailure)
        {
            return saved;
        }

        if (before is not null && group is not null)
        {
            var left = group.Status == HotelPOS.Contracts.Enums.TableGroupStatus.Active
                ? TableGroups.SnapshotOf(group)
                : new GroupSnapshot(before.GroupId, before.PrimaryTableId, before.PrimaryTableCode, new[] { before.PrimaryTableId }, new[] { before.PrimaryTableCode });
            var stillJoined = group.Status == HotelPOS.Contracts.Enums.TableGroupStatus.Active;
            _afterCommit.Enqueue(async () =>
            {
                await _events.PublishGroupChangedAsync(left, active: stillJoined);
                await _events.PublishTableJoinedAsync(left.PrimaryTableId, left.PrimaryTableCode, null, left.TableIds, left.TableCodes, joined: stillJoined);
            });
        }

        if (primary is not null)
        {
            var p = primary;
            _afterCommit.Enqueue(() => _events.PublishStatusAsync(p));
        }

        return saved;
    }
}
