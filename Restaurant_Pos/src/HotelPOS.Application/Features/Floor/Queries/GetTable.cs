using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Queries;

public sealed record GetTableQuery(int Id) : IQuery<TableDetailDto>, IRequirePermission
{
    public string Permission => Permissions.TablesView;
}

internal sealed class GetTableHandler : IQueryHandler<GetTableQuery, TableDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public GetTableHandler(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<TableDetailDto>> Handle(GetTableQuery request, CancellationToken cancellationToken)
    {
        var serverTime = _clock.UtcNow;
        var table = await _db.Tables.AsNoTracking()
            .Include(t => t.Section)
            .Include(t => t.CurrentOrder)
            .Include(t => t.MergedInto)
            .Include(t => t.MergedTables)
            .Include(t => t.Chairs)
            .FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken);
        if (table is null)
        {
            return AppErrors.NotFound("Table", request.Id);
        }

        TableOrderSummaryDto? currentOrder = null;
        if (table.CurrentOrderId is { } orderId)
        {
            currentOrder = await _db.Orders.AsNoTracking()
                .Where(o => o.Id == orderId)
                .Select(o => new TableOrderSummaryDto
                {
                    OrderId = o.Id,
                    OrderNumber = o.OrderNumber,
                    Status = o.Status,
                    WaiterName = _db.Users.Where(u => u.Id == o.WaiterId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
                    ItemCount = o.Items.Where(i => i.Status != OrderItemStatus.Cancelled).Sum(i => i.Quantity),
                })
                .FirstOrDefaultAsync(cancellationToken);
        }

        var upcoming = await _db.Reservations.AsNoTracking()
            .Where(r => r.TableId == table.Id
                && r.Status == ReservationStatus.Booked
                && r.StartTimeUtc <= serverTime.AddMinutes(HotelPOS.Contracts.Reservations.ReservationLimits.ReservedSoonWindowMinutes)
                && r.EndTimeUtc >= serverTime)
            .OrderBy(r => r.StartTimeUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var upcomingDto = upcoming is null ? null : HotelPOS.Application.Features.Reservations.ReservationMapping.ToSummaryDto(upcoming, table.Code);

        decimal? orderTotal = null;
        if (table.CurrentOrderId is { } totalOrderId)
        {
            orderTotal = await _db.OrderItems.AsNoTracking()
                .Where(i => i.OrderId == totalOrderId && i.Status != OrderItemStatus.Cancelled)
                .SumAsync(i => (i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity, cancellationToken);
        }

        var activeLinks = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && oc.Chair!.TableId == table.Id)
            .Select(oc => new
            {
                oc.ChairId,
                oc.OrderId,
                OrderNumber = oc.Order!.OrderNumber,
                WaiterId = oc.Order.WaiterId,
                WaiterName = _db.Users.Where(u => u.Id == oc.Order.WaiterId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
            })
            .ToDictionaryAsync(x => x.ChairId, cancellationToken);

        var chairDtos = table.Chairs.OrderBy(c => c.Number).Select(c =>
        {
            var hasOrder = activeLinks.TryGetValue(c.Id, out var holder);
            return new ChairDto
            {
                Id = c.Id,
                TableId = c.TableId,
                Number = c.Number,
                Status = c.Status,
                ActiveOrderId = hasOrder ? holder!.OrderId : null,
                ActiveOrderNumber = hasOrder ? holder!.OrderNumber : null,
                WaiterId = hasOrder ? holder!.WaiterId : null,
                WaiterName = hasOrder ? holder!.WaiterName : null,
                ReservationId = c.Status == ChairStatus.Reserved ? upcomingDto?.Id : null,
                ReservationName = c.Status == ChairStatus.Reserved ? upcomingDto?.CustomerName : null,
                RowVersion = HotelPOS.Application.Common.RowVersions.Encode(c.RowVersion),
            };
        }).ToList();

        var runningTotal = await _db.OrderItems.AsNoTracking()
            .Where(i => i.Status != OrderItemStatus.Cancelled
                && _db.Orders.Any(o => o.Id == i.OrderId && o.TableId == table.Id
                    && o.Status != OrderStatus.Paid && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled))
            .SumAsync(i => (i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity, cancellationToken);

        return new TableDetailDto
        {
            Table = TableMapping.ToDto(table, table.Section?.Name ?? string.Empty, upcomingDto, orderTotal, chairDtos, runningTotal > 0 ? runningTotal : orderTotal),
            CurrentOrder = currentOrder,
            ServerTimeUtc = serverTime,
        };
    }
}
