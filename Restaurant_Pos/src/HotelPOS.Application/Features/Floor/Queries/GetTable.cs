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
    private readonly ICurrentUser _currentUser;

    public GetTableHandler(IAppDbContext db, IClock clock, ICurrentUser currentUser)
    {
        _db = db;
        _clock = clock;
        _currentUser = currentUser;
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

        // A joined table is billed on the order of its primary table (MT2): opening it leads to that order, with the same masking.
        var isMember = table.MergedIntoTableId is not null;
        var ordersTableId = table.MergedIntoTableId ?? table.Id;
        var currentOrderId = table.CurrentOrderId;
        if (isMember)
        {
            currentOrderId = await _db.TableGroupMembers.AsNoTracking()
                .Where(m => m.TableId == table.Id && m.LeftAtUtc == null)
                .Select(m => m.Group!.PrimaryOrderId)
                .FirstOrDefaultAsync(cancellationToken)
                ?? table.MergedInto?.CurrentOrderId
                ?? await _db.Tables.AsNoTracking().Where(t => t.Id == ordersTableId).Select(t => t.CurrentOrderId).FirstOrDefaultAsync(cancellationToken);
        }

        TableOrderSummaryDto? currentOrder = null;
        if (currentOrderId is { } orderId)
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
        if (currentOrderId is { } totalOrderId)
        {
            orderTotal = await _db.OrderItems.AsNoTracking()
                .Where(i => i.OrderId == totalOrderId && i.Status != OrderItemStatus.Cancelled)
                .SumAsync(i => ((i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity) + (i.PackagingPerLine ? i.PackagingCharge : 0m), cancellationToken);
        }

        var viewerId = _currentUser.UserId;
        var isPrivileged = BillLetterHelper.IsPrivilegedViewer(_currentUser);

        var activeTableOrders = await _db.Orders.AsNoTracking()
            .Where(o => o.TableId == ordersTableId
                && o.Status != OrderStatus.Paid
                && o.Status != OrderStatus.Completed
                && o.Status != OrderStatus.Cancelled)
            .Select(o => new
            {
                o.Id,
                TableId = o.TableId!.Value,
                o.OrderNumber,
                o.WaiterId,
                WaiterName = _db.Users.Where(u => u.Id == o.WaiterId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
                o.BillLetter,
                o.GuestCount,
                Total = o.Items.Where(i => i.Status != OrderItemStatus.Cancelled)
                    .Sum(i => ((i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity) + (i.PackagingPerLine ? i.PackagingCharge : 0m)),
            })
            .ToListAsync(cancellationToken);

        var activeOrderInfos = activeTableOrders
            .Select(x => new ActiveTableOrderInfo(x.Id, x.TableId, x.OrderNumber, x.WaiterId, x.WaiterName, x.BillLetter, x.GuestCount, x.Total))
            .ToList();
        var orderInfoById = activeOrderInfos.ToDictionary(x => x.Id);

        var activeLinks = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && oc.Chair!.TableId == table.Id)
            .Select(oc => new
            {
                oc.ChairId,
                oc.OrderId,
                ChairNumber = oc.Chair!.Number,
            })
            .ToListAsync(cancellationToken);

        var chairByChairId = activeLinks
            .Where(x => orderInfoById.ContainsKey(x.OrderId))
            .ToDictionary(x => x.ChairId, x => orderInfoById[x.OrderId]);

        foreach (var (chairId, paid) in await PaidSeatedHolders.LoadAsync(_db, table.Id, cancellationToken))
        {
            chairByChairId.TryAdd(chairId, paid);
        }

        var chairNumbersByOrderId = activeLinks
            .GroupBy(x => x.OrderId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.ChairNumber).OrderBy(n => n).ToList());

        var billLetters = isMember
            ? BillLetterHelper.LettersForCapacity(table.Capacity).Select(l => new BillLetterDto { Letter = l, State = BillLetterState.Free }).ToList()
            : BillLetterHelper.BuildBillLetters(table.Capacity, activeOrderInfos, chairNumbersByOrderId, viewerId, isPrivileged);

        var chairDtos = table.Chairs.Where(c => c.IsActive).OrderBy(c => c.Number).Select(c =>
        {
            var hasOrder = chairByChairId.TryGetValue(c.Id, out var holder);
            var dto = new ChairDto
            {
                Id = c.Id,
                TableId = c.TableId,
                TableCode = table.Code,
                Number = c.Number,
                Status = c.Status,
                BillLetter = hasOrder ? holder!.BillLetter : null,
                ActiveOrderId = hasOrder ? holder!.Id : null,
                ActiveOrderNumber = hasOrder ? holder!.OrderNumber : null,
                WaiterId = hasOrder ? holder!.WaiterId : null,
                WaiterName = hasOrder ? holder!.WaiterName : null,
                ReservationId = c.Status == ChairStatus.Reserved ? upcomingDto?.Id : null,
                ReservationName = c.Status == ChairStatus.Reserved ? upcomingDto?.CustomerName : null,
                RowVersion = HotelPOS.Application.Common.RowVersions.Encode(c.RowVersion),
            };
            return BillLetterHelper.ApplyPrivacy(dto, viewerId, isPrivileged);
        }).ToList();

        var visibleOrders = isPrivileged
            ? activeOrderInfos
            : activeOrderInfos.Where(o => viewerId.HasValue && o.WaiterId == viewerId.Value).ToList();
        decimal? visibleRunningTotal = visibleOrders.Count > 0 ? visibleOrders.Sum(o => o.Total) : null;
        if (!isPrivileged && currentOrder is not null && activeOrderInfos.Any(o => o.Id == currentOrder.OrderId && o.WaiterId != viewerId))
        {
            currentOrder = null;
            orderTotal = null;
        }

        var tableDto = TableMapping.ToDto(table, table.Section?.Name ?? string.Empty, upcomingDto, isMember ? null : orderTotal, chairDtos, visibleRunningTotal ?? orderTotal, billLetters);
        if (isMember)
        {
            // The amount belongs to the primary table; the joined table never shows it again (no double counting).
            tableDto = tableDto with { CurrentOrderId = currentOrder?.OrderId, CurrentOrderNumber = currentOrder?.OrderNumber, RunningBillTotal = null, GuestCount = tableDto.OccupiedChairCount > 0 ? tableDto.OccupiedChairCount : tableDto.Chairs.Count > 0 ? null : tableDto.GuestCount };
        }

        var groupViews = await TableGroupViews.LoadAsync(_db, cancellationToken);
        if (groupViews.TryGetValue(table.Id, out var groupView))
        {
            int? groupOrderNumber = null;
            if (groupView.PrimaryOrderId is { } groupOrderId && activeOrderInfos.FirstOrDefault(o => o.Id == groupOrderId) is { } groupOrder && (isPrivileged || groupOrder.WaiterId == viewerId))
            {
                groupOrderNumber = groupOrder.OrderNumber;
            }

            tableDto = tableDto with { TableGroupId = groupView.GroupId, GroupTableCodes = groupView.Codes, IsGroupPrimary = groupView.PrimaryTableId == table.Id, GroupOrderNumber = groupOrderNumber };
        }

        // Client UAT 2026-12-10: a joined table shows the shared order's progress (Preparing, Ready...), like its primary; its chairs keep their own state.
        var primaryTableId = table.MergedIntoTableId ?? (groupView is not null && groupView.PrimaryTableId != table.Id ? groupView.PrimaryTableId : (int?)null);
        if (primaryTableId is { } partyPrimaryId)
        {
            var primaryStatus = table.MergedInto?.Id == partyPrimaryId
                ? table.MergedInto.Status
                : await _db.Tables.AsNoTracking().Where(t => t.Id == partyPrimaryId).Select(t => (TableStatus?)t.Status).FirstOrDefaultAsync(cancellationToken);
            tableDto = tableDto with { Status = SharedPartyStatus.Project(tableDto.Status, primaryStatus) };
        }

        return new TableDetailDto
        {
            Table = tableDto,
            CurrentOrder = currentOrder,
            ServerTimeUtc = serverTime,
        };
    }
}
