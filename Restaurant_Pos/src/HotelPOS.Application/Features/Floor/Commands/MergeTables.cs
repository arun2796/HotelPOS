using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using MediatR;
using Microsoft.EntityFrameworkCore;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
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
    private readonly FloorTables _tables;
    private readonly ISender _sender;

    public MergeTablesHandler(IAuditTrail audit, FloorTables tables, ISender sender)
    {
        _audit = audit;
        _tables = tables;
        _sender = sender;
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

        // "Merge" (the button on a seated table) is the join command with two manners of its own: the party must already sit,
        // and asking again for a table that is already joined is an error, not a quiet repeat.
        if (primary.Status is TableStatus.Available or TableStatus.OutOfService or TableStatus.Billing)
        {
            return AppErrors.BusinessRule($"Table {primary.Code} must have seated guests (and no bill requested) before another table is merged into it.");
        }

        if (companion.IsMerged)
        {
            return new AppError(ErrorCodes.TableHasOtherGuests, $"Table {companion.Code} is already joined to a table, so it cannot be merged again.");
        }

        _audit.Add(AuditActions.TableMerged, nameof(Table), primary.Id.ToString(),
            newValues: new { Primary = primary.Code, Companion = companion.Code });
        var joined = await _sender.Send(new JoinTablesToGroupCommand(primary.Id, new[] { companion.Id }), cancellationToken);
        return joined.IsFailure ? joined.Error! : TableMapping.ToDto(primary, primary.Section!.Name);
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
    private readonly FloorTables _tables;
    private readonly ISender _sender;

    public UnmergeTableHandler(IAppDbContext db, FloorTables tables, ISender sender)
    {
        _db = db;
        _tables = tables;
        _sender = sender;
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

        // Tracked next to the companion, so the removal also takes it out of the primary table's list.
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

        return await _sender.Send(new RemoveTableFromGroupCommand(companion.Id), cancellationToken);
    }
}
