using System.Globalization;
using FluentValidation;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Commands;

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
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly TableEvents _events;
    private readonly TableGroups _groups;

    public JoinTablesHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, TableEvents events, TableGroups groups)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _events = events;
        _groups = groups;
    }

    public async Task<Result<TableJoinDto>> Handle(JoinTablesCommand command, CancellationToken cancellationToken)
    {
        var req = command.Input;
        var companionIds = req.TableIds.Where(id => id != req.PrimaryTableId).Distinct().ToList();
        if (companionIds.Count == 0)
        {
            return AppErrors.Validation("tableIds", "Choose at least one companion table distinct from the primary table.");
        }

        var primary = await _db.Tables
            .Include(t => t.Section)
            .Include(t => t.MergedTables)
            .Include(t => t.Chairs)
            .FirstOrDefaultAsync(t => t.Id == req.PrimaryTableId, cancellationToken);
        if (primary is null)
        {
            return AppErrors.NotFound("Table", req.PrimaryTableId);
        }

        var companions = await _db.Tables
            .Include(t => t.Section)
            .Include(t => t.MergedTables)
            .Include(t => t.Chairs)
            .Where(t => companionIds.Contains(t.Id))
            .ToListAsync(cancellationToken);

        foreach (var missingId in companionIds.Where(id => companions.All(c => c.Id != id)))
        {
            return AppErrors.NotFound("Table", missingId);
        }

        var joined = await _groups.JoinAsync(primary, companions, overrideReservation: false, cancellationToken);
        if (joined.IsFailure)
        {
            return joined.Error!;
        }

        var group = joined.Value;
        _audit.Add(AuditActions.TablesJoined, nameof(TableJoin), primary.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { Primary = primary.Code, Companions = companions.Select(c => c.Code).ToList() });

        await _db.SaveChangesAsync(cancellationToken);

        var allIds = group.ActiveTableIds.OrderBy(id => id).ToList();
        var allCodes = group.ActiveMembers.Select(m => m.Table!.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
        var join = await _db.TableJoins.AsNoTracking().OrderByDescending(j => j.Id).FirstAsync(j => j.IsActive && j.PrimaryTableId == primary.Id, cancellationToken);

        _afterCommit.Enqueue(async () =>
        {
            await _events.PublishTableJoinedAsync(primary.Id, primary.Code, primary.CurrentOrderId, allIds, allCodes, joined: true);
            await _events.PublishStatusAsync(primary);
            foreach (var companion in companions)
            {
                await _events.PublishStatusAsync(companion);
            }
        });

        return new TableJoinDto
        {
            Id = join.Id,
            PrimaryTableId = primary.Id,
            PrimaryTableCode = primary.Code,
            ParentOrderId = join.ParentOrderId,
            TableIds = allIds,
            TableCodes = allCodes,
            IsActive = true,
            JoinedAtUtc = join.JoinedAtUtc,
        };
    }
}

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
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly TableEvents _events;
    private readonly TableGroups _groups;

    public UnjoinTablesHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, TableEvents events, TableGroups groups)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _events = events;
        _groups = groups;
    }

    public async Task<Result<TableDto>> Handle(UnjoinTablesCommand command, CancellationToken cancellationToken)
    {
        var primary = await _db.Tables
            .Include(t => t.Section)
            .Include(t => t.MergedTables).ThenInclude(m => m.Chairs)
            .Include(t => t.Chairs)
            .FirstOrDefaultAsync(t => t.Id == command.Input.PrimaryTableId, cancellationToken);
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

        var companions = primary.MergedTables.ToList();
        var companionCodes = companions.Select(c => c.Code).ToList();
        await _groups.CloseAsync(primary, cancellationToken);

        _audit.Add(AuditActions.TablesUnjoined, nameof(TableJoin), primary.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { Primary = primary.Code, Unjoined = companionCodes });

        await _db.SaveChangesAsync(cancellationToken);

        _afterCommit.Enqueue(async () =>
        {
            await _events.PublishTableJoinedAsync(primary.Id, primary.Code, null, new[] { primary.Id }, new[] { primary.Code }, joined: false);
            await _events.PublishStatusAsync(primary);
            foreach (var companion in companions)
            {
                await _events.PublishStatusAsync(companion);
            }
        });

        return TableMapping.ToDto(primary, primary.Section?.Name ?? string.Empty);
    }
}
