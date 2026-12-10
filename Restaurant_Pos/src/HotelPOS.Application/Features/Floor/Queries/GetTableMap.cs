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
        if (includeInactive && !_currentUser.HasPermission(Permissions.TablesManage))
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
        // PERF (Phase 16): one joined include of MergedTables x Chairs repeated a table per merged table x chair. MergedTables is loaded by
        // a second query instead and EF fixes it up (so these two queries are tracked: the context is request-scoped and this handler never saves).
        var tables = await _db.Tables
            .Include(t => t.CurrentOrder).Include(t => t.MergedInto).Include(t => t.Chairs)
            .Where(t => includeInactive || t.IsActive)
            .ToListAsync(cancellationToken);
        var primaryIds = tables.Select(t => t.Id).ToList();
        if (primaryIds.Count > 0)
        {
            await _db.Tables.Where(t => t.MergedIntoTableId != null && primaryIds.Contains(t.MergedIntoTableId.Value)).LoadAsync(cancellationToken);
        }

        var viewerId = _currentUser.UserId;
        var isPrivileged = BillLetterHelper.IsPrivilegedViewer(_currentUser);

        var tableIds = tables.Select(t => t.Id).ToList();
        var activeOrders = tableIds.Count == 0
            ? new List<ActiveTableOrderInfo>()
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
                    o.BillLetter,
                    o.GuestCount,
                    Total = o.Items.Where(i => i.Status != HotelPOS.Contracts.Enums.OrderItemStatus.Cancelled)
                        .Sum(i => ((i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity) + (i.PackagingPerLine ? i.PackagingCharge : 0m)),
                })
                .ToListAsync(cancellationToken))
                .Select(x => new ActiveTableOrderInfo(x.Id, x.TableId, x.OrderNumber, x.WaiterId, x.WaiterName, x.BillLetter, x.GuestCount, x.Total))
                .ToList();

        var orderInfoById = activeOrders.ToDictionary(x => x.Id);
        var activeOrderIds = activeOrders.Select(o => o.Id).ToList();
        var rawChairLinks = tableIds.Count == 0 || activeOrderIds.Count == 0
            ? new List<(int ChairId, int OrderId, int ChairNumber)>()
            : (await _db.OrderChairs.AsNoTracking()
                .Where(oc => oc.IsActive && activeOrderIds.Contains(oc.OrderId))
                .Select(oc => new { oc.ChairId, oc.OrderId, ChairNumber = oc.Chair!.Number })
                .ToListAsync(cancellationToken))
                .Select(x => (x.ChairId, x.OrderId, x.ChairNumber))
                .ToList();

        var activeChairLinks = rawChairLinks
            .Where(x => orderInfoById.ContainsKey(x.OrderId))
            .ToDictionary(x => x.ChairId, x => orderInfoById[x.OrderId]);

        foreach (var (chairId, paid) in await PaidSeatedHolders.LoadAsync(_db, null, cancellationToken))
        {
            activeChairLinks.TryAdd(chairId, paid);
        }

        var chairNumbersByOrderId = rawChairLinks
            .GroupBy(x => x.OrderId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ChairNumber).OrderBy(n => n).ToList());

        var groupViews = await TableGroupViews.LoadAsync(_db, cancellationToken);
        // The shared order of every open group, by the primary table that carries it.
        var partyOrderByPrimary = (await _db.TableGroups.AsNoTracking()
                .Where(g => g.Status == HotelPOS.Contracts.Enums.TableGroupStatus.Active && g.PrimaryOrderId != null)
                .Select(g => new { g.PrimaryTableId, g.PrimaryOrderId })
                .ToListAsync(cancellationToken))
            .ToDictionary(g => g.PrimaryTableId, g => g.PrimaryOrderId);

        var ordersByTable = activeOrders.GroupBy(x => x.TableId).ToDictionary(g => g.Key, g => (IReadOnlyCollection<ActiveTableOrderInfo>)g.ToList());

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
                        var tableOrders = ordersByTable.GetValueOrDefault(t.Id, Array.Empty<ActiveTableOrderInfo>());
                        var billLetters = BillLetterHelper.BuildBillLetters(t.Capacity, tableOrders, chairNumbersByOrderId, viewerId, isPrivileged);
                        var chairDtos = t.Chairs.Where(c => c.IsActive).OrderBy(c => c.Number).Select(c =>
                        {
                            var hasOrder = activeChairLinks.TryGetValue(c.Id, out var holder);
                            var dto = new ChairDto
                            {
                                Id = c.Id,
                                TableId = c.TableId,
                                TableCode = t.Code,
                                Number = c.Number,
                                Status = c.Status,
                                BillLetter = hasOrder ? holder!.BillLetter : null,
                                ActiveOrderId = hasOrder ? holder!.Id : null,
                                ActiveOrderNumber = hasOrder ? holder!.OrderNumber : null,
                                WaiterId = hasOrder ? holder!.WaiterId : null,
                                WaiterName = hasOrder ? holder!.WaiterName : null,
                                ReservationId = c.Status == HotelPOS.Contracts.Enums.ChairStatus.Reserved ? upcoming?.Id : null,
                                ReservationName = c.Status == HotelPOS.Contracts.Enums.ChairStatus.Reserved ? upcoming?.CustomerName : null,
                                RowVersion = HotelPOS.Application.Common.RowVersions.Encode(c.RowVersion),
                            };
                            return BillLetterHelper.ApplyPrivacy(dto, viewerId, isPrivileged);
                        }).ToList();

                        var visibleOrders = isPrivileged
                            ? tableOrders
                            : tableOrders.Where(o => viewerId.HasValue && o.WaiterId == viewerId.Value).ToList();
                        decimal? runningTotal = visibleOrders.Count > 0 ? visibleOrders.Sum(o => o.Total) : null;
                        decimal? currentOrderTotal = t.CurrentOrderId is { } oid && orderInfoById.TryGetValue(oid, out var co)
                            && (isPrivileged || (viewerId.HasValue && co.WaiterId == viewerId.Value))
                            ? co.Total
                            : null;

                        var dto = TableMapping.ToDto(t, s.Name, upcoming, currentOrderTotal, chairDtos, runningTotal, billLetters);
                        if (!isPrivileged && t.CurrentOrderId is { } curId && orderInfoById.TryGetValue(curId, out var curOrder) && curOrder.WaiterId != viewerId)
                        {
                            dto = dto with { CurrentOrderId = null, CurrentOrderNumber = null };
                        }

                        // A joined table leads to the order of its party (MT2) under the same masking; the amount stays on the primary (no double counting).
                        if (t.MergedIntoTableId is { } primaryId)
                        {
                            var partyOrderId = partyOrderByPrimary.GetValueOrDefault(primaryId) ?? tables.FirstOrDefault(p => p.Id == primaryId)?.CurrentOrderId;
                            ActiveTableOrderInfo? party = null;
                            var visible = partyOrderId is { } pid && orderInfoById.TryGetValue(pid, out party) && (isPrivileged || party!.WaiterId == viewerId);
                            dto = dto with { CurrentOrderId = visible ? party!.Id : null, CurrentOrderNumber = visible ? party!.OrderNumber : null, RunningBillTotal = null };
                            // Client UAT 2026-12-10: the joined table shows the shared order's progress, not a bare "Occupied".
                            dto = dto with { Status = SharedPartyStatus.Project(dto.Status, tables.FirstOrDefault(p => p.Id == primaryId)?.Status) };
                        }

                        if (groupViews.TryGetValue(t.Id, out var groupView))
                        {
                            int? groupOrderNumber = null;
                            if (groupView.PrimaryOrderId is { } groupOrderId && orderInfoById.TryGetValue(groupOrderId, out var groupOrder) && (isPrivileged || groupOrder.WaiterId == viewerId))
                            {
                                groupOrderNumber = groupOrder.OrderNumber;
                            }

                            dto = dto with
                            {
                                TableGroupId = groupView.GroupId,
                                GroupTableCodes = groupView.Codes,
                                IsGroupPrimary = groupView.PrimaryTableId == t.Id,
                                GroupOrderNumber = groupOrderNumber,
                                // The tile counts the guests sitting at its own chairs; the whole party is on the primary details.
                                // Client UAT 2026-12-09 (merged tables): a joined table with nobody on its chairs yet shows no guests ("4 seats"), never the party size.
                                GuestCount = dto.OccupiedChairCount > 0 ? dto.OccupiedChairCount : dto.Chairs.Count > 0 ? null : dto.GuestCount,
                                Status = groupView.PrimaryTableId == t.Id
                                    ? dto.Status
                                    : SharedPartyStatus.Project(dto.Status, tables.FirstOrDefault(p => p.Id == groupView.PrimaryTableId)?.Status),
                            };
                        }

                        return dto;
                    })
                    .ToList(),
            }).ToList(),
        };
    }
}
