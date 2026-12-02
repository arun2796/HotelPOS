using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Floor.Commands;

// Chairs that were being cleaned (Floor.CleaningRequired) are wiped: they become Free and the table can be seated again.
public sealed record MarkChairsCleanCommand(int TableId, IReadOnlyList<int> ChairIds)
    : ICommand<TableDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.TablesOperate;
}

internal sealed class MarkChairsCleanHandler : ICommandHandler<MarkChairsCleanCommand, TableDto>
{
    private readonly FloorTables _tables;
    private readonly ChairLifecycle _chairs;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly TableEvents _events;
    private readonly TableMerges _merges;

    public MarkChairsCleanHandler(FloorTables tables, ChairLifecycle chairs, IAuditTrail audit, IAfterCommit afterCommit, TableEvents events, TableMerges merges)
    {
        _merges = merges;
        _tables = tables;
        _chairs = chairs;
        _audit = audit;
        _afterCommit = afterCommit;
        _events = events;
    }

    public async Task<Result<TableDto>> Handle(MarkChairsCleanCommand command, CancellationToken cancellationToken)
    {
        if (command.ChairIds.Count == 0)
        {
            return AppErrors.Validation("chairIds", "Choose at least one chair.");
        }

        var table = await _tables.LoadAsync(command.TableId, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", command.TableId);
        }

        var cleaned = await _chairs.MarkChairsCleanAsync(table, command.ChairIds, _merges, cancellationToken);
        if (cleaned.IsFailure)
        {
            return cleaned.Error!;
        }

        _audit.Add(AuditActions.ChairsCleaned, nameof(HotelPOS.Domain.Floor.Table), table.Id.ToString(), newValues: new
        {
            Table = table.Code,
            Chairs = cleaned.Value.Select(c => c.Number).OrderBy(n => n).ToList(),
        });
        _afterCommit.Enqueue(() => _events.PublishStatusAsync(table));
        return await _tables.SaveAsync(table, table.Section!.Name, publish: false, cancellationToken);
    }
}
