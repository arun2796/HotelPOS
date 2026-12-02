using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Application.Features.Floor.Commands;

// The captain pushes a second table against the party's table: the companion locks (nobody can open an order on it)
// and everything the party orders goes on the primary table's order and bill.
public sealed record MergeTablesCommand(int PrimaryTableId, MergeTablesRequest Input)
    : ICommand<TableDto>, IHasInput<MergeTablesRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.TablesOperate;
}

public sealed class MergeTablesRequestValidator : AbstractValidator<MergeTablesRequest>
{
    public MergeTablesRequestValidator()
    {
        RuleFor(x => x.CompanionTableId).GreaterThan(0);
    }
}

internal sealed class MergeTablesHandler : ICommandHandler<MergeTablesCommand, TableDto>
{
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly FloorTables _tables;
    private readonly TableEvents _events;
    private readonly TableGroups _groups;

    public MergeTablesHandler(IAuditTrail audit, IAfterCommit afterCommit, FloorTables tables, TableEvents events, TableGroups groups)
    {
        _audit = audit;
        _afterCommit = afterCommit;
        _tables = tables;
        _events = events;
        _groups = groups;
    }

    public async Task<Result<TableDto>> Handle(MergeTablesCommand command, CancellationToken cancellationToken)
    {
        var primary = await _tables.LoadAsync(command.PrimaryTableId, cancellationToken);
        if (primary is null)
        {
            return AppErrors.NotFound("Table", command.PrimaryTableId);
        }

        var companion = await _tables.LoadAsync(command.Input.CompanionTableId, cancellationToken);
        if (companion is null)
        {
            return AppErrors.NotFound("Table", command.Input.CompanionTableId);
        }

        // "Merge" (the button on a seated table) is the join command with two extra manners of its own: the party must already sit,
        // and asking again for a table that is already joined is an error, not a quiet repeat.
        if (primary.Status is TableStatus.Available or TableStatus.OutOfService or TableStatus.Billing)
        {
            return AppErrors.BusinessRule($"Table {primary.Code} must have seated guests (and no bill requested) before another table is merged into it.");
        }

        if (companion.IsMerged)
        {
            return new AppError(ErrorCodes.TableHasOtherGuests, $"Table {companion.Code} is already joined to a table, so it cannot be merged again.");
        }

        var joined = await _groups.JoinAsync(primary, new[] { companion }, overrideReservation: false, cancellationToken);
        if (joined.IsFailure)
        {
            return joined.Error!;
        }

        _audit.Add(AuditActions.TableMerged, nameof(Table), primary.Id.ToString(),
            newValues: new { Primary = primary.Code, Companion = companion.Code });
        var result = await _tables.SaveAsync(primary, primary.Section!.Name, publish: true, cancellationToken);
        if (result.IsSuccess)
        {
            _afterCommit.Enqueue(() => _events.PublishStatusAsync(companion));
        }

        return result;
    }
}

// Takes a companion table back out of its party (a merge made by mistake, or the extra table is no longer needed).
public sealed record UnmergeTableCommand(int CompanionTableId) : ICommand<TableDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.TablesOperate;
}

internal sealed class UnmergeTableHandler : ICommandHandler<UnmergeTableCommand, TableDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly FloorTables _tables;
    private readonly TableEvents _events;

    private readonly TableGroups _groups;
    private readonly IClock _clock;

    public UnmergeTableHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, FloorTables tables, TableEvents events, TableGroups groups, IClock clock)
    {
        _groups = groups;
        _clock = clock;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _tables = tables;
        _events = events;
    }

    public async Task<Result<TableDto>> Handle(UnmergeTableCommand command, CancellationToken cancellationToken)
    {
        var companion = await _tables.LoadAsync(command.CompanionTableId, cancellationToken);
        if (companion is null)
        {
            return AppErrors.NotFound("Table", command.CompanionTableId);
        }

        if (companion.MergedIntoTableId is not { } primaryId)
        {
            return AppErrors.BusinessRule($"Table {companion.Code} is not merged with another table.");
        }

        // Tracked next to the companion, so Unmerge also takes it out of the primary table's list.
        var primary = await _tables.LoadAsync(primaryId, cancellationToken);
        if (primary?.CurrentOrderId is { } openOrderId)
        {
            var seatsGivenBack = HotelPOS.Domain.Floor.TableSeats.CodesFor(companion.Code, companion.Capacity);
            var used = await _db.OrderItems.AsNoTracking()
                .Where(i => i.OrderId == openOrderId && i.Status != HotelPOS.Contracts.Enums.OrderItemStatus.Cancelled && i.SeatCode != null)
                .Select(i => i.SeatCode!)
                .ToListAsync(cancellationToken);
            if (used.SelectMany(u => HotelPOS.Contracts.Floor.SeatSelection.Parse(u)).Any(s => seatsGivenBack.Contains(s, StringComparer.OrdinalIgnoreCase)))
            {
                return AppErrors.BusinessRule($"Seats of {companion.Code} are still used by the open order. Move or cancel those dishes before unmerging.");
            }

            var guests = await _db.Orders.AsNoTracking().Where(o => o.Id == openOrderId).Select(o => o.GuestCount).FirstOrDefaultAsync(cancellationToken);
            if (guests > primary.Capacity)
            {
                return AppErrors.BusinessRule($"The table has {guests} guests but {primary.Code} seats only {primary.Capacity}. Lower the guest count before unmerging {companion.Code}.");
            }
        }

        var primaryCode = companion.MergedInto?.Code ?? string.Empty;
        var group = await _groups.FindByPrimaryAsync(primaryId, cancellationToken);
        if (group is not null)
        {
            // MT8: guests still seated on the companion must be moved or released first.
            try
            {
                group.Remove(companion, companion.HasOccupiedChairs, _clock.UtcNow);
            }
            catch (DomainException ex)
            {
                return TableGroups.ToError(ex);
            }

            if (group.ActiveMembers.Count() == 1)
            {
                group.Close(_clock.UtcNow);
            }

            if (primary is not null)
            {
                await _groups.SyncJoinRowAsync(primary, group, _clock.UtcNow, cancellationToken);
            }
        }
        else
        {
            companion.Unmerge();
        }

        _audit.Add(AuditActions.TableUnmerged, nameof(Table), companion.Id.ToString(),
            newValues: new { Primary = primaryCode, Companion = companion.Code });
        var result = await _tables.SaveAsync(companion, companion.Section!.Name, publish: true, cancellationToken);
        if (result.IsSuccess && primary is not null)
        {
            _afterCommit.Enqueue(() => _events.PublishStatusAsync(primary));
        }

        return result;
    }
}
