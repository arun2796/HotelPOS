using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Commands;

public sealed record ReleaseTableCommand(int Id) : ICommand<TableDto>, IRequirePermission
{
    public string Permission => Permissions.TablesOperate;
}

internal sealed class ReleaseTableHandler : ICommandHandler<ReleaseTableCommand, TableDto>
{
    private readonly FloorTables _tables;
    private readonly TableMerges _merges;
    private readonly IAppDbContext _db;
    private readonly ISender _sender;

    public ReleaseTableHandler(FloorTables tables, TableMerges merges, IAppDbContext db, ISender sender)
    {
        _tables = tables;
        _merges = merges;
        _db = db;
        _sender = sender;
    }

    public async Task<Result<TableDto>> Handle(ReleaseTableCommand command, CancellationToken cancellationToken)
    {
        var table = await _tables.LoadAsync(command.Id, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", command.Id);
        }

        // Keypad "Occupy" now seats the party as an empty draft that holds real chairs (FLR-002). Releasing such a table gives the
        // chairs back by cancelling that empty order, with the same ownership rule as cancelling any order (its waiter or a manager).
        if (table.CurrentOrderId is { } seatedOrderId
            && await _db.Orders.AsNoTracking().AnyAsync(o => o.Id == seatedOrderId && o.Status == OrderStatus.Draft && !o.Items.Any(i => i.Status != OrderItemStatus.Cancelled), cancellationToken))
        {
            var cancelled = await _sender.Send(new CancelOrderCommand(seatedOrderId, new CancelOrderRequest { Reason = "Table released: the seated party left before ordering." }), cancellationToken);
            if (cancelled.IsFailure)
            {
                return cancelled.Error!;
            }

            var released = await _tables.LoadAsync(command.Id, cancellationToken);
            return released is null ? AppErrors.NotFound("Table", command.Id) : TableMapping.ToDto(released);
        }

        if (table.Status != TableStatus.Occupied)
        {
            return AppErrors.InvalidState($"Table {table.Code} is {table.Status} and cannot be released.", TableMapping.ToDto(table));
        }

        // Phase 4: a table with an active order is released by closing or cancelling the order.
        if (table.CurrentOrderId is not null)
        {
            return AppErrors.BusinessRule($"Table {table.Code} has an active order. Close or cancel the order first.");
        }

        table.Release();
        await _merges.ReleaseCompanionsAsync(table, cancellationToken);
        return await _tables.SaveAsync(table, table.Section!.Name, publish: true, cancellationToken);
    }
}
