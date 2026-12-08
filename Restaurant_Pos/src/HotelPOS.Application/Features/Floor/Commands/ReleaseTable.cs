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

        // UAT-04 (owner trial 2026-12-08): a paid group still sitting (BD-01) leaves the table Occupied with no current order. Releasing it
        // set the table Available while the group's chairs stayed PaidSeated, and nothing could free them afterwards. A group that holds chairs
        // is marked departed instead, which frees only its own chairs.
        var holders = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && (oc.Chair!.TableId == table.Id || oc.Chair.Table!.MergedIntoTableId == table.Id))
            .Select(oc => new { oc.OrderId, oc.Order!.OrderNumber, oc.Order.BillLetter, oc.Order.Status, oc.Chair!.Number })
            .ToListAsync(cancellationToken);
        if (holders.Count > 0)
        {
            var groups = holders.GroupBy(h => new { h.OrderId, h.OrderNumber, h.BillLetter, h.Status })
                .Select(g => (string.IsNullOrWhiteSpace(g.Key.BillLetter) ? $"#{g.Key.OrderNumber}" : $"Bill {g.Key.BillLetter} (#{g.Key.OrderNumber})")
                    + $" on chair{(g.Count() > 1 ? "s" : string.Empty)} {string.Join(",", g.Select(h => h.Number).OrderBy(n => n))}"
                    + (g.Key.Status is OrderStatus.Paid or OrderStatus.Completed ? " has paid and is still seated" : " is still seated"));
            return AppErrors.BusinessRule($"Table {table.Code} cannot be released: {string.Join("; ", groups)}. Mark the group departed to free its chairs.");
        }

        table.Release();
        await _merges.ReleaseCompanionsAsync(table, cancellationToken);
        return await _tables.SaveAsync(table, table.Section!.Name, publish: true, cancellationToken);
    }
}
