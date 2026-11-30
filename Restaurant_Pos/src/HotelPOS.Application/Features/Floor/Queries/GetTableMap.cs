using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Queries;

public sealed record GetTableMapQuery(bool IncludeInactive) : IQuery<TableMapDto>, IRequirePermission
{
    public string Permission => Permissions.TablesView;
}

internal sealed class GetTableMapHandler : IQueryHandler<GetTableMapQuery, TableMapDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;

    public GetTableMapHandler(IAppDbContext db, IClock clock, ICurrentUser currentUser)
    {
        _db = db;
        _clock = clock;
        _currentUser = currentUser;
    }

    public async Task<Result<TableMapDto>> Handle(GetTableMapQuery request, CancellationToken cancellationToken)
    {
        var includeInactive = request.IncludeInactive;
        if (includeInactive && !(_currentUser.IsInRole(Roles.Admin) || _currentUser.IsInRole(Roles.Manager)))
        {
            return AppErrors.Forbidden("Only managers can list inactive tables.");
        }

        // Taken before reading: any event stamped later is not (or not certainly) reflected in this map.
        var serverTime = _clock.UtcNow;

        var sections = await _db.Sections.AsNoTracking()
            .Where(s => includeInactive || s.IsActive)
            .OrderBy(s => s.SortOrder)
            .ThenBy(s => s.Name)
            .ToListAsync(cancellationToken);
        var tables = await _db.Tables.AsNoTracking()
            .Include(t => t.CurrentOrder).Include(t => t.MergedInto).Include(t => t.MergedTables).Include(t => t.Chairs)
            .Where(t => includeInactive || t.IsActive)
            .ToListAsync(cancellationToken);

        var tableIds = tables.Select(t => t.Id).ToList();
        var activeOrders = tableIds.Count == 0
            ? new List<(int Id, int TableId, int OrderNumber, int WaiterId, string WaiterName, int GuestCount, decimal Total)>()
            : (await _db.Orders.AsNoTracking()
                .Where(o => o.TableId != null
                    && tableIds.Contains(o.TableId.Value)
                    && o.Status != HotelPOS.Contracts.Enums.OrderStatus.Paid
                    && o.Status != HotelPOS.Contracts.Enums.OrderStatus.Completed
                    && o.Status != HotelPOS.Contracts.Enums.OrderStatus.Cancelled)
                .Select(o => new
                {
                    o.Id,
                    TableId = o.TableId!.Value,
                    o.OrderNumber,
                    o.WaiterId,
                    WaiterName = _db.Users.Where(u => u.Id == o.WaiterId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
                    o.GuestCount,
                    Total = o.Items.Where(i => i.Status != HotelPOS.Contracts.Enums.OrderItemStatus.Cancelled)
                        .Sum(i => (i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity),
                })
                .ToListAsync(cancellationToken))
                .Select(x => (x.Id, x.TableId, x.OrderNumber, x.WaiterId, x.WaiterName, x.GuestCount, x.Total))
                .ToList();

        var orderInfoById = activeOrders.ToDictionary(x => x.Id);
        var orderTotalByTable = activeOrders.GroupBy(x => x.TableId).ToDictionary(g => g.Key, g => g.Sum(x => x.Total));
        var activeChairLinks = tableIds.Count == 0
            ? new Dictionary<int, (int OrderId, int OrderNumber, int WaiterId, string WaiterName)>()
            : (await _db.OrderChairs.AsNoTracking()
                .Where(oc => oc.IsActive && activeOrders.Select(o => o.Id).Contains(oc.OrderId))
                .Select(oc => new { oc.ChairId, oc.OrderId })
                .ToListAsync(cancellationToken))
                .Where(x => orderInfoById.ContainsKey(x.OrderId))
                .ToDictionary(x => x.ChairId, x =>
                {
                    var info = orderInfoById[x.OrderId];
                    return (OrderId: info.Id, info.OrderNumber, info.WaiterId, info.WaiterName);
                });

        var totals = activeOrders.ToDictionary(x => x.Id, x => x.Total);

        var windowEnd = serverTime.AddMinutes(HotelPOS.Contracts.Reservations.ReservationLimits.ReservedSoonWindowMinutes);
        var upcomingReservations = await _db.Reservations.AsNoTracking()
            .Where(r => r.Status == HotelPOS.Contracts.Enums.ReservationStatus.Booked
                && r.StartTimeUtc <= windowEnd
                && r.EndTimeUtc >= serverTime)
            .OrderBy(r => r.StartTimeUtc)
            .ToListAsync(cancellationToken);

        var upcomingByTable = upcomingReservations
            .GroupBy(r => r.TableId)
            .ToDictionary(
                g => g.Key,
                g => HotelPOS.Application.Features.Reservations.ReservationMapping.ToSummaryDto(g.First()));

        var bySection = tables.ToLookup(t => t.SectionId);
        return new TableMapDto
        {
            ServerTimeUtc = serverTime,
            Sections = sections.Select(s => new TableMapSectionDto
            {
                Id = s.Id,
                Name = s.Name,
                SortOrder = s.SortOrder,
                IsActive = s.IsActive,
                Tables = bySection[s.Id]
                    .OrderBy(t => t.SortOrder == 0 ? int.MaxValue : t.SortOrder)
                    .ThenBy(t => t.Code, StringComparer.Ordinal)
                    .Select(t =>
                    {
                        var upcoming = upcomingByTable.GetValueOrDefault(t.Id);
                        var chairDtos = t.Chairs.OrderBy(c => c.Number).Select(c =>
                        {
                            var hasOrder = activeChairLinks.TryGetValue(c.Id, out var holder);
                            return new ChairDto
                            {
                                Id = c.Id,
                                TableId = c.TableId,
                                Number = c.Number,
                                Status = c.Status,
                                ActiveOrderId = hasOrder ? holder.OrderId : null,
                                ActiveOrderNumber = hasOrder ? holder.OrderNumber : null,
                                WaiterId = hasOrder ? holder.WaiterId : null,
                                WaiterName = hasOrder ? holder.WaiterName : null,
                                ReservationId = c.Status == HotelPOS.Contracts.Enums.ChairStatus.Reserved ? upcoming?.Id : null,
                                ReservationName = c.Status == HotelPOS.Contracts.Enums.ChairStatus.Reserved ? upcoming?.CustomerName : null,
                                RowVersion = HotelPOS.Application.Common.RowVersions.Encode(c.RowVersion),
                            };
                        }).ToList();
                        var runningTotal = orderTotalByTable.TryGetValue(t.Id, out var rt) ? rt
                            : (t.CurrentOrderId is { } orderId && totals.TryGetValue(orderId, out var total) ? total : (decimal?)null);
                        return TableMapping.ToDto(t, s.Name, upcoming,
                            t.CurrentOrderId is { } oid && totals.TryGetValue(oid, out var ot) ? ot : null,
                            chairDtos, runningTotal);
                    })
                    .ToList(),
            }).ToList(),
        };
    }
}
