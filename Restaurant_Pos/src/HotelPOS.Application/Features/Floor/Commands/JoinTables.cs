using FluentValidation;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Commands;

// Legacy route POST api/tables/join: an adapter over JoinTablesToGroupCommand that answers in the old TableJoinDto shape.
public sealed record JoinTablesCommand(JoinTablesRequest Input)
    : ICommand<TableJoinDto>, IHasInput<JoinTablesRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.TablesOperate;
}

public sealed class JoinTablesRequestValidator : AbstractValidator<JoinTablesRequest>
{
    public JoinTablesRequestValidator()
    {
        RuleFor(x => x.PrimaryTableId).GreaterThan(0);
        RuleFor(x => x.TableIds).NotEmpty().WithMessage("Choose at least one companion table to join.");
        RuleForEach(x => x.TableIds).GreaterThan(0);
    }
}

internal sealed class JoinTablesHandler : ICommandHandler<JoinTablesCommand, TableJoinDto>
{
    private readonly IAppDbContext _db;
    private readonly ISender _sender;

    public JoinTablesHandler(IAppDbContext db, ISender sender)
    {
        _db = db;
        _sender = sender;
    }

    public async Task<Result<TableJoinDto>> Handle(JoinTablesCommand command, CancellationToken cancellationToken)
    {
        var req = command.Input;
        var joined = await _sender.Send(new JoinTablesToGroupCommand(req.PrimaryTableId, req.TableIds, req.OverrideReservation), cancellationToken);
        if (joined.IsFailure)
        {
            return joined.Error!;
        }

        var group = joined.Value;
        var join = await _db.TableJoins.AsNoTracking().OrderByDescending(j => j.Id).FirstOrDefaultAsync(j => j.IsActive && j.PrimaryTableId == group.PrimaryTableId, cancellationToken);
        return new TableJoinDto
        {
            Id = join?.Id ?? 0,
            PrimaryTableId = group.PrimaryTableId,
            PrimaryTableCode = group.PrimaryTableCode,
            ParentOrderId = group.PrimaryOrderId,
            TableIds = group.TableIds,
            TableCodes = group.TableCodes,
            IsActive = true,
            JoinedAtUtc = join?.JoinedAtUtc ?? group.OpenedAtUtc,
        };
    }
}

// Legacy route POST api/tables/unjoin: removes every companion of the primary table, which ends the group.
public sealed record UnjoinTablesCommand(UnjoinTablesRequest Input)
    : ICommand<TableDto>, IHasInput<UnjoinTablesRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.TablesOperate;
}

public sealed class UnjoinTablesRequestValidator : AbstractValidator<UnjoinTablesRequest>
{
    public UnjoinTablesRequestValidator()
    {
        RuleFor(x => x.PrimaryTableId).GreaterThan(0);
    }
}

internal sealed class UnjoinTablesHandler : ICommandHandler<UnjoinTablesCommand, TableDto>
{
    private readonly IAppDbContext _db;
    private readonly ISender _sender;
    private readonly FloorTables _tables;

    public UnjoinTablesHandler(IAppDbContext db, ISender sender, FloorTables tables)
    {
        _db = db;
        _sender = sender;
        _tables = tables;
    }

    public async Task<Result<TableDto>> Handle(UnjoinTablesCommand command, CancellationToken cancellationToken)
    {
        var primary = await _tables.LoadAsync(command.Input.PrimaryTableId, cancellationToken);
        if (primary is null)
        {
            return AppErrors.NotFound("Table", command.Input.PrimaryTableId);
        }

        // The group ends by itself when its party leaves (BD-03), so asking to unjoin a table that is no longer joined is not an error.
        if (primary.MergedTables.Count == 0)
        {
            return TableMapping.ToDto(primary, primary.Section?.Name ?? string.Empty);
        }

        var involvedIds = new[] { primary.Id }.Concat(primary.MergedTables.Select(m => m.Id)).ToList();
        var hasOpenOrder = primary.CurrentOrderId is not null
            || primary.HasOccupiedChairs
            || primary.MergedTables.Any(m => m.CurrentOrderId is not null || m.HasOccupiedChairs)
            || await _db.Orders.AsNoTracking().AnyAsync(
                o => o.TableId.HasValue
                    && involvedIds.Contains(o.TableId.Value)
                    && o.Status != OrderStatus.Completed
                    && o.Status != OrderStatus.Cancelled,
                cancellationToken);
        if (hasOpenOrder)
        {
            return AppErrors.BusinessRule($"Cannot unjoin table {primary.Code} while an order is open.");
        }

        foreach (var companion in primary.MergedTables.OrderBy(m => m.Id).ToList())
        {
            var removed = await _sender.Send(new RemoveTableFromGroupCommand(companion.Id), cancellationToken);
            if (removed.IsFailure)
            {
                return removed.Error!;
            }
        }

        return TableMapping.ToDto(primary, primary.Section?.Name ?? string.Empty);
    }
}
