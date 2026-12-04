using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders.Commands;

// The paid group has left the table (BD-01): its chairs are freed (or sent to cleaning) and nobody else's are touched.
public sealed record MarkGroupDepartedCommand(int OrderId)
    : ICommand<OrderDetailDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class MarkGroupDepartedHandler : ICommandHandler<MarkGroupDepartedCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly OrderSteps _orders;
    private readonly ChairLifecycle _chairs;
    private readonly TableMerges _merges;
    private readonly TableEvents _tableEvents;

    public MarkGroupDepartedHandler(IAppDbContext db, IAuditTrail audit, IAfterCommit afterCommit, OrderSteps orders, ChairLifecycle chairs, TableMerges merges, TableEvents tableEvents)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _orders = orders;
        _chairs = chairs;
        _merges = merges;
        _tableEvents = tableEvents;
    }

    public async Task<Result<OrderDetailDto>> Handle(MarkGroupDepartedCommand command, CancellationToken cancellationToken)
    {
        var (order, error) = await _orders.LoadForChangeAsync(command.OrderId, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        if (order!.Status is not (OrderStatus.Paid or OrderStatus.Completed))
        {
            return AppErrors.InvalidState($"Order {order.OrderNumber} is not paid yet. Take payment, or cancel the order, before the group leaves.");
        }

        var table = order.TableId is { } tableId
            ? await _db.Tables.Include(t => t.Chairs).Include(t => t.MergedTables).FirstOrDefaultAsync(t => t.Id == tableId, cancellationToken)
            : null;
        var left = await _chairs.MarkDepartedAsync(order, table, _merges, cancellationToken);
        if (left.Count > 0)
        {
            _audit.Add(AuditActions.OrderGroupDeparted, nameof(Order), order.Id.ToString(), newValues: new
            {
                order.OrderNumber,
                Table = table?.Code,
                Chairs = left.Select(c => c.Number).OrderBy(n => n).ToList(),
            });
            if (table is not null)
            {
                _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table));
            }
        }

        return await _orders.SaveAsync(order, cancellationToken);
    }
}
