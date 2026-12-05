using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Queries;

/// <summary>HPOS-F001: Active tables where the authenticated waiter currently owns at least one open dine-in order.</summary>
public sealed record GetMyTablesQuery : IQuery<WaiterTablesOverviewDto>;

internal sealed class GetMyTablesHandler : IQueryHandler<GetMyTablesQuery, WaiterTablesOverviewDto>
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;

    public GetMyTablesHandler(IAppDbContext db, ICurrentUser currentUser, IClock clock)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<Result<WaiterTablesOverviewDto>> Handle(GetMyTablesQuery request, CancellationToken cancellationToken)
    {
        var serverTime = _clock.UtcNow;
        var waiterId = _currentUser.UserId ?? 0;
        if (waiterId <= 0)
        {
            return new WaiterTablesOverviewDto { ServerTimeUtc = serverTime };
        }

        var showOrderAmounts = _currentUser.HasPermission(Permissions.OrdersCreate)
            || _currentUser.HasPermission(Permissions.BillingOperate)
            || _currentUser.HasPermission(Permissions.ReportsView);

        var activeOrders = await _db.Orders.AsNoTracking()
            // PERF (Phase 16): no Items / Modifiers here; the order amount is summed in SQL below for the waiter's own orders only.
            .Where(o => o.TableId != null
                && ((o.Status != OrderStatus.Paid
                        && o.Status != OrderStatus.Completed
                        && o.Status != OrderStatus.Cancelled)
                    // FPG wave 2 (BD-04b, BD-29): payment neither collects the food nor sends the party home. The waiter's own paid order
                    // stays on the card while a kitchen ticket is still open or its party still holds chairs, until picked up / Departed.
                    || (o.WaiterId == waiterId
                        && (o.Status == OrderStatus.Paid || o.Status == OrderStatus.Completed)
                        && (_db.OrderChairs.Any(oc => oc.OrderId == o.Id && oc.IsActive)
                            || _db.KitchenOrders.Any(k => k.OrderId == o.Id
                                && (k.Status == KitchenOrderStatus.New || k.Status == KitchenOrderStatus.Accepted
                                    || k.Status == KitchenOrderStatus.Preparing || k.Status == KitchenOrderStatus.Ready))))))
            .ToListAsync(cancellationToken);

        // Owner decision 2026-12-05 (counter combine): when the counter combines this waiter's order into another waiter's order, the guests
        // and their food stay at this waiter's table. That table stays on this waiter's cards, showing the combined group, while the group
        // still holds chairs there or a ticket that came from this waiter's order is still open.
        var handedOver = await _db.Orders.AsNoTracking()
            .Where(s => s.WaiterId == waiterId && s.Status == OrderStatus.Cancelled && s.ConsolidatedIntoOrderId != null && s.TableId != null
                && (_db.OrderChairs.Any(oc => oc.OrderId == s.ConsolidatedIntoOrderId && oc.IsActive && oc.Chair!.TableId == s.TableId)
                    || _db.KitchenOrders.Any(k => k.MergedFromOrderId == s.Id
                        && (k.Status == KitchenOrderStatus.New || k.Status == KitchenOrderStatus.Accepted
                            || k.Status == KitchenOrderStatus.Preparing || k.Status == KitchenOrderStatus.Ready))))
            .Select(s => new { TableId = s.TableId!.Value, TargetId = s.ConsolidatedIntoOrderId!.Value })
            .ToListAsync(cancellationToken);
        var missingTargets = handedOver.Select(h => h.TargetId).Where(id => activeOrders.All(o => o.Id != id)).Distinct().ToList();
        if (missingTargets.Count > 0)
        {
            activeOrders.AddRange(await _db.Orders.AsNoTracking()
                .Where(o => missingTargets.Contains(o.Id) && o.TableId != null && o.Status != OrderStatus.Cancelled)
                .ToListAsync(cancellationToken));
        }

        if (activeOrders.Count == 0)
        {
            return new WaiterTablesOverviewDto { ServerTimeUtc = serverTime };
        }

        var tables = await _db.Tables.AsNoTracking()
            .Include(t => t.Section)
            .Include(t => t.MergedInto)
            .Include(t => t.MergedTables)
            .Where(t => t.IsActive && t.Status != TableStatus.Available)
            .ToDictionaryAsync(t => t.Id, cancellationToken);

        // A combined order can also hold chairs on a table that is neither its own nor joined to it: it is a group on that table too.
        var activeIds = activeOrders.Select(o => o.Id).ToList();
        var chairTables = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.IsActive && activeIds.Contains(oc.OrderId))
            .Select(oc => new { oc.OrderId, oc.Chair!.TableId })
            .Distinct()
            .ToListAsync(cancellationToken);

        int EffectiveTableId(int rawTableId) =>
            tables.TryGetValue(rawTableId, out var raw) && tables.ContainsKey(raw.MergedIntoTableId ?? raw.Id) ? raw.MergedIntoTableId ?? raw.Id : 0;

        // Normalize companion tables to their primary table so merged tables aggregate cleanly as one party.
        var ordersById = activeOrders.ToDictionary(o => o.Id);
        var placements = activeOrders.Select(o => (TableId: o.TableId!.Value, OrderId: o.Id))
            .Concat(chairTables.Select(c => (c.TableId, c.OrderId)))
            .Concat(handedOver.Where(h => ordersById.ContainsKey(h.TargetId)).Select(h => (h.TableId, OrderId: h.TargetId)));
        var byEffectiveTable = new Dictionary<int, List<Order>>();
        var tablesOfOrder = new Dictionary<int, HashSet<int>>();
        foreach (var (rawTableId, orderId) in placements)
        {
            var effectiveTableId = EffectiveTableId(rawTableId);
            if (effectiveTableId == 0)
            {
                continue;
            }

            if (!byEffectiveTable.TryGetValue(effectiveTableId, out var list))
            {
                list = new List<Order>();
                byEffectiveTable[effectiveTableId] = list;
            }

            var order = ordersById[orderId];
            if (!list.Contains(order))
            {
                list.Add(order);
            }

            if (!tablesOfOrder.TryGetValue(orderId, out var placed))
            {
                placed = new HashSet<int>();
                tablesOfOrder[orderId] = placed;
            }

            placed.Add(effectiveTableId);
        }

        var handedTo = handedOver.Select(h => (TableId: EffectiveTableId(h.TableId), OrderId: h.TargetId)).ToHashSet();
        bool IsMine(Order o, int tableId) => o.WaiterId == waiterId || handedTo.Contains((tableId, o.Id));

        // A ticket shows on the table its KOT header names when its order sits on several tables; otherwise on the order's own table.
        int TicketTableId(Domain.Kitchen.KitchenOrder ticket, Order order)
        {
            var placed = tablesOfOrder.GetValueOrDefault(order.Id);
            if (placed is null || placed.Count <= 1)
            {
                return placed?.FirstOrDefault() ?? 0;
            }

            var labelled = placed.FirstOrDefault(id => string.Equals(tables[id].Code, ticket.TableLabelAtCreate, StringComparison.OrdinalIgnoreCase));
            return labelled != 0 ? labelled : EffectiveTableId(order.TableId!.Value);
        }

        var ownedEntries = byEffectiveTable
            .Where(kv => kv.Value.Any(o => IsMine(o, kv.Key)))
            .ToList();

        if (ownedEntries.Count == 0)
        {
            return new WaiterTablesOverviewDto { ServerTimeUtc = serverTime };
        }

        var myOrderIds = ownedEntries
            .SelectMany(kv => kv.Value.Where(o => IsMine(o, kv.Key)).Select(o => o.Id))
            .Distinct()
            .ToList();

        var ticketsByOrder = (await _db.KitchenOrders.AsNoTracking()
                .Include(k => k.Items)
                .Where(k => myOrderIds.Contains(k.OrderId))
                .ToListAsync(cancellationToken))
            .ToLookup(k => k.OrderId);

        var billsByOrder = (await _db.Bills.AsNoTracking()
                .Where(b => myOrderIds.Contains(b.OrderId) && b.Status != BillStatus.Voided)
                .ToListAsync(cancellationToken))
            .ToLookup(b => b.OrderId);

        // Same figure as Order.ApproxSubtotal (non-cancelled lines, modifiers included), computed by the database for orders with no bill.
        var approxByOrder = new Dictionary<int, decimal>();
        if (showOrderAmounts)
        {
            var unbilled = myOrderIds.Where(id => !billsByOrder.Contains(id)).ToList();
            if (unbilled.Count > 0)
            {
                var lines = await _db.OrderItems.AsNoTracking()
                    .Where(i => unbilled.Contains(i.OrderId) && i.Status != OrderItemStatus.Cancelled)
                    .Select(i => new { i.OrderId, Total = ((i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity) + (i.PackagingPerLine ? i.PackagingCharge : 0m) })
                    .ToListAsync(cancellationToken);
                approxByOrder = lines.GroupBy(l => l.OrderId).ToDictionary(g => g.Key, g => g.Sum(l => l.Total));
            }
        }

        decimal AmountOf(int orderId)
        {
            var orderBills = billsByOrder[orderId].ToList();
            return orderBills.Count > 0 ? orderBills.Sum(b => b.GrandTotal) : approxByOrder.GetValueOrDefault(orderId);
        }

        var rows = new List<MyTableDto>(ownedEntries.Count);
        foreach (var (tableId, allOrdersOnTable) in ownedEntries)
        {
            var table = tables[tableId];
            var myOrders = allOrdersOnTable.Where(o => IsMine(o, tableId)).ToList();
            var otherCount = allOrdersOnTable.Count - myOrders.Count;

            var myTickets = myOrders.SelectMany(o => ticketsByOrder[o.Id].Where(t => TicketTableId(t, o) == tableId)).ToList();
            var readyTickets = myTickets.Where(t => t.Status == KitchenOrderStatus.Ready).ToList();
            var readyItemCount = readyTickets.SelectMany(t => t.Items).Where(i => !i.IsCancelled).Sum(i => i.Quantity);

            // A paid order is waiting for pickup / Departed, not for a bill: its settled bill is not a bill request.
            var billingOrders = myOrders.Where(o => o.Status is not (OrderStatus.Paid or OrderStatus.Completed)).ToList();
            var myBills = myOrders.SelectMany(o => billsByOrder[o.Id]).ToList();
            var billingBills = billingOrders.SelectMany(o => billsByOrder[o.Id]).ToList();
            var billStatus = ResolveBillRequestStatus(billingOrders, billingBills);
            var hasBillRequested = billStatus != "None";

            var primaryOrder = myOrders
                .OrderBy(o => AttentionRank(o.Status))
                .ThenByDescending(o => o.SubmittedAt ?? o.CreatedAt)
                .First();

            // An order that spans two tables shows its amount on both cards; the totals below count it once.
            decimal? amount = showOrderAmounts ? myOrders.Sum(o => AmountOf(o.Id)) : null;

            var lastActivity = ComputeLastActivity(table.OccupiedAt, myOrders, myTickets, myBills);
            var guestCount = table.GuestCount ?? myOrders.Max(o => o.GuestCount);

            rows.Add(new MyTableDto
            {
                TableId = table.Id,
                TableCode = table.Code,
                TableName = table.Name,
                SectionName = table.Section?.Name ?? string.Empty,
                MergedTableCodes = table.MergedTables.Select(m => m.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
                TableStatus = table.Status,
                GuestCount = guestCount,
                ActiveOrderCount = myOrders.Count,
                PrimaryOrderId = primaryOrder.Id,
                PrimaryOrderNumber = primaryOrder.OrderNumber,
                PrimaryOrderStatus = primaryOrder.Status,
                ReadyItemCount = readyItemCount,
                ReadyTicketCount = readyTickets.Count,
                BillRequestStatus = billStatus,
                HasBillRequested = hasBillRequested,
                LastActivityUtc = lastActivity,
                OrderAmount = amount,
                HasOtherWaiterOrders = otherCount > 0,
                OtherWaiterOrderCount = otherCount,
            });
        }

        rows = rows
            .OrderBy(r => r.ReadyItemCount > 0 ? 0 : r.HasBillRequested ? 1 : 2)
            .ThenBy(r => r.TableCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new WaiterTablesOverviewDto
        {
            Tables = rows,
            TableCount = rows.Count,
            TotalGuestCount = rows.Sum(r => r.GuestCount),
            ActiveOrderCount = myOrderIds.Count,
            ReadyItemCount = rows.Sum(r => r.ReadyItemCount),
            BillRequestedCount = rows.Count(r => r.HasBillRequested),
            TotalOrderAmount = showOrderAmounts ? myOrderIds.Sum(AmountOf) : 0m,
            ServerTimeUtc = serverTime,
        };
    }

    private static string ResolveBillRequestStatus(IReadOnlyList<Order> orders, IReadOnlyList<Bill> bills)
    {
        if (bills.Any(b => b.PaymentStatus == PaymentStatus.PartiallyPaid))
        {
            return "Partially paid";
        }

        if (bills.Any(b => b.Status == BillStatus.Finalized) || orders.Any(o => o.Status == OrderStatus.Billed))
        {
            return "Billed";
        }

        if (bills.Count > 0 || orders.Any(o => o.Status == OrderStatus.BillRequested))
        {
            return "Bill requested";
        }

        return "None";
    }

    private static int AttentionRank(OrderStatus status) => status switch
    {
        OrderStatus.Ready => 0,
        OrderStatus.BillRequested => 1,
        OrderStatus.Billed => 2,
        OrderStatus.Preparing => 3,
        OrderStatus.Accepted => 4,
        OrderStatus.Submitted => 5,
        OrderStatus.Served => 6,
        _ => 7,
    };

    private static DateTime ComputeLastActivity(
        DateTime? occupiedAt,
        IReadOnlyList<Order> orders,
        IReadOnlyList<Domain.Kitchen.KitchenOrder> tickets,
        IReadOnlyList<Bill> bills)
    {
        var timestamps = new List<DateTime>();
        if (occupiedAt is { } occ)
        {
            timestamps.Add(occ);
        }

        foreach (var o in orders)
        {
            timestamps.Add(o.CreatedAt);
            if (o.SubmittedAt is { } s) timestamps.Add(s);
            if (o.ServedAt is { } sv) timestamps.Add(sv);
            if (o.BillRequestedAt is { } br) timestamps.Add(br);
        }

        foreach (var t in tickets)
        {
            timestamps.Add(t.CreatedAt);
            if (t.AcceptedAt is { } a) timestamps.Add(a);
            if (t.StartedAt is { } st) timestamps.Add(st);
            if (t.ReadyAt is { } r) timestamps.Add(r);
        }

        foreach (var b in bills)
        {
            timestamps.Add(b.CreatedAt);
            if (b.FinalizedAt is { } f) timestamps.Add(f);
        }

        return timestamps.Count == 0 ? DateTime.UtcNow : timestamps.Max();
    }
}
