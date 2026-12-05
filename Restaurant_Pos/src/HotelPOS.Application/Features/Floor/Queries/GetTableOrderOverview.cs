using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Floor.Queries;

/// <summary>
/// HPOS-F003: Server-calculated multi-table live order overview. All monetary summaries are aggregated on the server
/// without double-counting merged companion tables, split bills, voided bills, or multiple partial payments.
/// </summary>
public sealed record GetTableOrderOverviewQuery(IReadOnlyList<int>? SelectedTableIds = null)
    : IQuery<TableOrderOverviewDto>, IRequirePermission
{
    public string Permission => Permissions.TablesView;
}

internal sealed class GetTableOrderOverviewHandler : IQueryHandler<GetTableOrderOverviewQuery, TableOrderOverviewDto>
{
    private readonly IAppDbContext _db;
    private readonly IClock _clock;

    public GetTableOrderOverviewHandler(IAppDbContext db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<TableOrderOverviewDto>> Handle(GetTableOrderOverviewQuery request, CancellationToken cancellationToken)
    {
        var serverTime = _clock.UtcNow;

        var sections = await _db.Sections.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.SortOrder)
            .ThenBy(s => s.Name)
            .ToDictionaryAsync(s => s.Id, cancellationToken);

        var tables = await _db.Tables.AsNoTracking()
            .Include(t => t.MergedInto)
            .Include(t => t.MergedTables)
            .Where(t => t.IsActive)
            .OrderBy(t => t.Code)
            .ToListAsync(cancellationToken);

        var currentOrderIds = tables
            .Where(t => t.CurrentOrderId != null)
            .Select(t => t.CurrentOrderId!.Value)
            .ToHashSet();

        var activeOrders = await _db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .ThenInclude(i => i.Modifiers)
            .Where(o => o.TableId != null
                && (currentOrderIds.Contains(o.Id)
                    || (o.Status != OrderStatus.Paid && o.Status != OrderStatus.Completed && o.Status != OrderStatus.Cancelled)))
            .ToListAsync(cancellationToken);

        var orderIds = activeOrders.Select(o => o.Id).ToList();
        var waiterIds = activeOrders.Select(o => o.WaiterId).Distinct().ToList();

        var waiters = waiterIds.Count == 0
            ? new Dictionary<int, string>()
            : await _db.Users.AsNoTracking()
                .Where(u => waiterIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);

        var ticketsByOrder = orderIds.Count == 0
            ? Enumerable.Empty<KitchenOrder>().ToLookup(k => k.OrderId)
            : (await _db.KitchenOrders.AsNoTracking()
                .Include(k => k.Items)
                .Where(k => orderIds.Contains(k.OrderId))
                .ToListAsync(cancellationToken))
                .ToLookup(k => k.OrderId);

        var billsByOrder = orderIds.Count == 0
            ? Enumerable.Empty<Bill>().ToLookup(b => b.OrderId)
            : (await _db.Bills.AsNoTracking()
                .Include(b => b.Items)
                .Include(b => b.Payments)
                .Where(b => orderIds.Contains(b.OrderId) && b.Status != BillStatus.Voided)
                .ToListAsync(cancellationToken))
                .ToLookup(b => b.OrderId);

        var tableLookup = tables.ToDictionary(t => t.Id);
        var ordersByTable = new Dictionary<int, List<Order>>();
        foreach (var order in activeOrders)
        {
            if (order.TableId is not { } rawTableId || !tableLookup.TryGetValue(rawTableId, out var rawTable))
            {
                continue;
            }

            if (rawTable.Status == TableStatus.Available && rawTable.CurrentOrderId != order.Id)
            {
                continue;
            }

            var targetId = rawTable.MergedIntoTableId ?? rawTable.Id;
            if (!tableLookup.TryGetValue(targetId, out var targetTable) || targetTable.Status == TableStatus.Available)
            {
                continue;
            }

            if (!ordersByTable.TryGetValue(targetId, out var list))
            {
                list = new List<Order>();
                ordersByTable[targetId] = list;
            }

            list.Add(order);
        }

        var rows = new List<TableOverviewRowDto>(tables.Count);
        foreach (var table in tables)
        {
            var sectionName = sections.TryGetValue(table.SectionId, out var section) ? section.Name : string.Empty;
            var mergedCodes = table.MergedTables.Select(m => m.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();

            // Merged companion tables carry zero financial or guest counts of their own; the party sits on MergedInto.
            if (table.MergedIntoTableId is not null || table.Status == TableStatus.Available)
            {
                rows.Add(new TableOverviewRowDto
                {
                    TableId = table.Id,
                    TableCode = table.Code,
                    TableName = table.Name,
                    SectionId = table.SectionId,
                    SectionName = sectionName,
                    Capacity = table.Capacity,
                    TableStatus = table.Status,
                    GuestCount = table.MergedIntoTableId is not null ? 0 : (table.GuestCount ?? 0),
                    MergedIntoTableId = table.MergedIntoTableId,
                    MergedIntoTableCode = table.MergedInto?.Code,
                    MergedTableCodes = mergedCodes,
                    OccupiedAtUtc = table.OccupiedAt,
                    BillStatusSummary = table.MergedIntoTableId is not null ? $"Merged into {table.MergedInto?.Code}" : "No bill",
                    PaymentStatusSummary = "—",
                    KitchenStatusSummary = "—",
                });
                continue;
            }

            var tableOrders = ordersByTable.TryGetValue(table.Id, out var foundOrders)
                ? foundOrders.OrderBy(o => o.OrderNumber).ToList()
                : new List<Order>();

            var orderDtos = new List<TableOverviewOrderDto>(tableOrders.Count);
            foreach (var order in tableOrders)
            {
                var orderTickets = ticketsByOrder[order.Id].ToList();
                var orderBills = billsByOrder[order.Id].OrderBy(b => b.SplitIndex).ThenBy(b => b.Id).ToList();
                orderDtos.Add(ProjectOrder(order, table.Code, waiters.GetValueOrDefault(order.WaiterId, "Staff"), orderTickets, orderBills));
            }

            var assignedWaiters = orderDtos.Select(o => o.WaiterName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var primaryOrder = orderDtos.FirstOrDefault();

            var foodValue = orderDtos.Sum(o => o.FoodValue);
            var parcelCharges = orderDtos.Sum(o => o.ParcelCharges);
            var discounts = orderDtos.Sum(o => o.Discounts);
            var gstAmount = orderDtos.Sum(o => o.GstAmount);
            var billedTotal = orderDtos.Sum(o => o.BilledTotalValue);
            var estimatedUnbilled = orderDtos.Sum(o => o.EstimatedUnbilledValue);
            var totalOrderValue = billedTotal + estimatedUnbilled;
            var paidAmount = orderDtos.Sum(o => o.PaidAmount);
            var outstanding = orderDtos.Sum(o => o.OutstandingAmount);

            var billSummary = orderDtos.Count == 0
                ? "No bill"
                : SummarizeValues(orderDtos.Select(o => o.BillStatus));
            var paymentSummary = orderDtos.Count == 0
                ? "—"
                : SummarizeValues(orderDtos.Select(o => o.PaymentStatus));
            var kitchenSummary = orderDtos.Count == 0
                ? "—"
                : SummarizeValues(orderDtos.Select(o => o.KitchenStatusSummary));

            rows.Add(new TableOverviewRowDto
            {
                TableId = table.Id,
                TableCode = table.Code,
                TableName = table.Name,
                SectionId = table.SectionId,
                SectionName = sectionName,
                Capacity = table.Capacity,
                TableStatus = table.Status,
                GuestCount = table.GuestCount ?? (tableOrders.Count > 0 ? tableOrders.Max(o => o.GuestCount) : 0),
                MergedIntoTableId = table.MergedIntoTableId,
                MergedIntoTableCode = table.MergedInto?.Code,
                MergedTableCodes = mergedCodes,
                OccupiedAtUtc = table.OccupiedAt,
                ActiveOrderCount = orderDtos.Count,
                PrimaryOrderNumber = primaryOrder?.OrderNumber,
                AssignedWaiterSummary = assignedWaiters.Count == 0 ? "—" : string.Join(", ", assignedWaiters),
                FoodValue = foodValue,
                ParcelCharges = parcelCharges,
                Discounts = discounts,
                GstAmount = gstAmount,
                RoundOffAmount = orderDtos.Sum(o => o.RoundOffAmount),
                BilledTotalValue = billedTotal,
                EstimatedUnbilledValue = estimatedUnbilled,
                TotalOrderValue = totalOrderValue,
                PaidAmount = paidAmount,
                OutstandingAmount = outstanding,
                BillStatusSummary = billSummary,
                PaymentStatusSummary = paymentSummary,
                KitchenStatusSummary = kitchenSummary,
                Orders = orderDtos,
            });
        }

        rows = rows
            .OrderBy(r => sections.TryGetValue(r.SectionId, out var sec) ? sec.SortOrder : int.MaxValue)
            .ThenBy(r => r.TableCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var selectedSet = request.SelectedTableIds is { Count: > 0 }
            ? request.SelectedTableIds.Distinct().ToHashSet()
            : new HashSet<int>();

        var selectedRows = rows.Where(r => selectedSet.Contains(r.TableId)).ToList();

        return new TableOrderOverviewDto
        {
            Summary = new TableOverviewSummaryDto
            {
                SelectedTableCount = selectedRows.Count,
                ActiveTableCount = selectedRows.Count(r => !r.IsMergedCompanion && (r.TableStatus is not TableStatus.Available and not TableStatus.OutOfService || r.ActiveOrderCount > 0)),
                GuestCount = selectedRows.Sum(r => r.GuestCount),
                ActiveOrderCount = selectedRows.Sum(r => r.ActiveOrderCount),
                FoodValue = selectedRows.Sum(r => r.FoodValue),
                ParcelCharges = selectedRows.Sum(r => r.ParcelCharges),
                Discounts = selectedRows.Sum(r => r.Discounts),
                GstAmount = selectedRows.Sum(r => r.GstAmount),
                RoundOffAmount = selectedRows.Sum(r => r.RoundOffAmount),
                BilledTotalValue = selectedRows.Sum(r => r.BilledTotalValue),
                EstimatedUnbilledValue = selectedRows.Sum(r => r.EstimatedUnbilledValue),
                TotalOrderValue = selectedRows.Sum(r => r.TotalOrderValue),
                PaidAmount = selectedRows.Sum(r => r.PaidAmount),
                OutstandingAmount = selectedRows.Sum(r => r.OutstandingAmount),
            },
            Tables = rows,
            ServerTimeUtc = serverTime,
        };
    }

    private static TableOverviewOrderDto ProjectOrder(
        Order order,
        string tableCode,
        string waiterName,
        IReadOnlyList<KitchenOrder> tickets,
        IReadOnlyList<Bill> bills)
    {
        var ticketOfItem = new Dictionary<int, KitchenOrder>();
        foreach (var ticket in tickets)
        {
            foreach (var item in ticket.Items)
            {
                if (!item.IsCancelled || !ticketOfItem.ContainsKey(item.OrderItemId))
                {
                    ticketOfItem[item.OrderItemId] = ticket;
                }
            }
        }

        var activeItems = order.ActiveItems.ToList();
        var itemPackagingMap = activeItems.ToDictionary(i => i.Id, i => i.PackagingCharge);

        decimal foodValue;
        decimal parcelCharges;
        decimal discounts = 0m;
        decimal gstAmount = 0m;
        decimal roundOffAmount = 0m;
        decimal billedTotal = 0m;
        decimal estimatedUnbilled = 0m;
        decimal paidAmount = 0m;
        decimal outstanding;
        string billStatus;
        string paymentStatus;

        if (bills.Count > 0)
        {
            var subtotal = bills.Sum(b => b.Subtotal);
            parcelCharges = bills.SelectMany(b => b.Items)
                .Sum(bi => Money(bi.PackagingPerLine ? bi.PackagingCharge : itemPackagingMap.GetValueOrDefault(bi.OrderItemId) * bi.Quantity));
            foodValue = Math.Max(0m, subtotal - parcelCharges);
            discounts = bills.Sum(b => b.DiscountAmount);
            gstAmount = bills.Sum(b => b.TaxAmount);
            roundOffAmount = bills.Sum(b => b.RoundOff);
            billedTotal = bills.Sum(b => b.GrandTotal);
            paidAmount = bills.Sum(b => Math.Max(0m, b.PaidAmount - b.RefundedAmount));
            outstanding = bills.Sum(b => Math.Max(0m, b.GrandTotal - b.PaidAmount));
            billStatus = ResolveBillLabel(bills);
            paymentStatus = ResolvePaymentLabel(bills, paidAmount, billedTotal);
        }
        else
        {
            var approxTotal = activeItems.Sum(i => i.LineTotal);
            parcelCharges = activeItems.Sum(i => Money(i.ParcelChargeTotal));
            foodValue = Math.Max(0m, approxTotal - parcelCharges);
            estimatedUnbilled = approxTotal;
            outstanding = approxTotal;
            billStatus = order.Status == OrderStatus.BillRequested ? "Requested" : "Unbilled (est.)";
            paymentStatus = "Unpaid";
        }

        var seatGroups = activeItems
            .Where(i => i.SeatCode is not null)
            .GroupBy(i => i.SeatCode!)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var open = g.Select(i => ticketOfItem.GetValueOrDefault(i.Id))
                    .Where(t => t is not null && t.Status != KitchenOrderStatus.Cancelled)
                    .ToList();
                KitchenOrderStatus? ks = open.Count == 0
                    ? null
                    : open.All(t => t!.Status == KitchenOrderStatus.Completed)
                        ? KitchenOrderStatus.Completed
                        : open.Where(t => t!.Status != KitchenOrderStatus.Completed).Min(t => t!.Status);
                return new SeatGroupStatusDto
                {
                    SeatCode = g.Key,
                    ItemCount = g.Count(),
                    Quantity = g.Sum(x => x.Quantity),
                    KitchenStatus = ks,
                };
            })
            .ToList();

        var itemDtos = order.Items
            .OrderBy(i => i.BatchNumber)
            .ThenBy(i => i.Id)
            .Select(i => new TableOverviewItemDto
            {
                OrderItemId = i.Id,
                DisplayName = i.DisplayName,
                PortionName = i.PortionName,
                SeatCode = i.SeatCode,
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice,
                PackagingCharge = i.PackagingCharge,
                PackagingPerLine = i.PackagingPerLine,
                IsParcel = i.IsParcel,
                LineTotal = i.LineTotal,
                Status = i.Status,
                KitchenStatus = ticketOfItem.GetValueOrDefault(i.Id)?.Status,
                Modifiers = i.Modifiers.Count == 0 ? null : string.Join(", ", i.Modifiers.Select(m => m.Name)),
            })
            .ToList();

        var kitchenSummary = DeriveKitchenSummary(order.Status, tickets);

        return new TableOverviewOrderDto
        {
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            TableId = order.TableId ?? 0,
            TableCode = tableCode,
            WaiterId = order.WaiterId,
            WaiterName = waiterName,
            GuestCount = order.GuestCount,
            Status = order.Status,
            KitchenStatusSummary = kitchenSummary,
            OpenedAtUtc = order.SubmittedAt ?? order.CreatedAt,
            HasFinalizedOrOpenBills = bills.Count > 0,
            BillStatus = billStatus,
            PaymentStatus = paymentStatus,
            FoodValue = foodValue,
            ParcelCharges = parcelCharges,
            Discounts = discounts,
            GstAmount = gstAmount,
            RoundOffAmount = roundOffAmount,
            BilledTotalValue = billedTotal,
            EstimatedUnbilledValue = estimatedUnbilled,
            TotalOrderValue = billedTotal + estimatedUnbilled,
            PaidAmount = paidAmount,
            OutstandingAmount = outstanding,
            SeatGroups = seatGroups,
            Items = itemDtos,
        };
    }

    private static string DeriveKitchenSummary(OrderStatus orderStatus, IReadOnlyList<KitchenOrder> tickets)
    {
        var open = tickets.Where(t => t.Status != KitchenOrderStatus.Cancelled).ToList();
        if (open.Count == 0)
        {
            return orderStatus == OrderStatus.Draft ? "Draft" : orderStatus.ToString();
        }

        if (open.All(t => t.Status == KitchenOrderStatus.Completed))
        {
            return "Picked / Served";
        }

        if (open.Any(t => t.Status == KitchenOrderStatus.Ready))
        {
            var readyCount = open.Count(t => t.Status == KitchenOrderStatus.Ready);
            return readyCount == open.Count ? "Ready" : $"{readyCount}/{open.Count} Ready";
        }

        if (open.Any(t => t.Status == KitchenOrderStatus.Preparing))
        {
            return "Preparing";
        }

        if (open.Any(t => t.Status == KitchenOrderStatus.Accepted))
        {
            return "Accepted";
        }

        return "New";
    }

    private static string ResolveBillLabel(IReadOnlyList<Bill> bills)
    {
        if (bills.Count == 1)
        {
            return bills[0].Status switch
            {
                BillStatus.Settled => "Settled",
                BillStatus.Finalized => "Finalized",
                _ => "Open bill",
            };
        }

        var settled = bills.Count(b => b.Status == BillStatus.Settled);
        var finalized = bills.Count(b => b.Status == BillStatus.Finalized);
        return $"{bills.Count} split bills ({settled} settled, {finalized} finalized)";
    }

    private static string ResolvePaymentLabel(IReadOnlyList<Bill> bills, decimal paid, decimal total)
    {
        if (bills.All(b => b.Status == BillStatus.Settled) || (total > 0 && paid >= total))
        {
            return "Paid";
        }

        return paid > 0 ? "Partially paid" : "Unpaid";
    }

    private static string SummarizeValues(IEnumerable<string> values)
    {
        var distinct = values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return distinct.Count switch
        {
            0 => "—",
            1 => distinct[0],
            _ => string.Join(" · ", distinct.Take(2)) + (distinct.Count > 2 ? " …" : string.Empty),
        };
    }

    private static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
