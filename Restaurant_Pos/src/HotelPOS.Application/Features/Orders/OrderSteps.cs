using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Orders;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Orders;

// Steps shared by the order commands and queries.
internal sealed class OrderSteps
{
    // How long an order stays "in use" after its editor took it (AcquireOrderLockCommand refreshes it).
    public static readonly TimeSpan LockTtl = TimeSpan.FromMinutes(5);

    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;

    public OrderSteps(IAppDbContext db, ICurrentUser currentUser, IClock clock, IAuditTrail audit)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _audit = audit;
    }

    public int UserId => _currentUser.UserId ?? throw new InvalidOperationException("Orders require a signed-in user.");

    public bool MayCancelAny => _currentUser.HasPermission(Permissions.OrdersCancelAny);

    private bool MayEditAny => _currentUser.HasPermission(Permissions.OrdersEditAny);

    public bool IsWaiterOnly => HotelPOS.Application.Features.Security.StaffScope.IsWaiterOnly(_currentUser);

    // Another waiter has the order open for editing (taken in the last 5 minutes): changes to it wait. Every change goes through
    // LoadForChangeAsync, so the lock holds for all of them (SEC-004). A user who may edit any order (a manager) goes ahead, and the
    // override is written to the audit trail with the name of the waiter whose edit it overrode.
    public async Task<AppError?> EditLockErrorAsync(Order order, CancellationToken cancellationToken)
    {
        if (order.LockedByUserId is { } lockerId
            && lockerId != UserId
            && order.LockedAtUtc is { } lockedAt
            && lockedAt > _clock.UtcNow - LockTtl)
        {
            if (MayEditAny)
            {
                _audit.Add(AuditActions.OrderLockOverridden, nameof(Order), order.Id.ToString(),
                    newValues: new { order.OrderNumber, Holder = order.LockedByWaiterName, HolderUserId = lockerId });
                return null;
            }

            return AppErrors.OrderLocked($"Order #{order.OrderNumber} is in use by {order.LockedByWaiterName ?? "another waiter"}.", await GetDetailAsync(order.Id, cancellationToken));
        }

        return null;
    }

    // Phase 12 (SEC-008): a plain read of the same lock rule as EditLockErrorAsync (no audit row, no override), for the capabilities query.
    public async Task<bool> IsLockedByOtherAsync(int orderId, CancellationToken cancellationToken)
    {
        var cutoff = _clock.UtcNow - LockTtl;
        return await _db.Orders.AsNoTracking()
            .AnyAsync(o => o.Id == orderId && o.LockedByUserId != null && o.LockedByUserId != UserId && o.LockedAtUtc != null && o.LockedAtUtc > cutoff, cancellationToken);
    }

    // How the order stands, for the client of an append that was refused (ORD-010).
    public AppendConflictDto AppendConflict(Order order, string reason) => new()
    {
        OrderRowVersion = RowVersions.Encode(order.RowVersion),
        Reason = reason,
        CurrentItemsCount = order.ActiveItems.Count(),
    };

    public Task<bool> IsAnyWaiterEditAllowedAsync(CancellationToken cancellationToken) => AnyWaiterMayEditAsync(cancellationToken);

    public IQueryable<Order> WithItems() =>
        _db.Orders.Include(o => o.Table).Include(o => o.OrderChairs).ThenInclude(oc => oc.Chair).ThenInclude(c => c!.Table).Include(o => o.Items).ThenInclude(i => i.Modifiers);

    // counterCombine: owner decision 2026-12-05 — the counter (billing.operate) may combine waiting bills of DIFFERENT waiters' orders.
    // Only the bill-combine path passes it; editing another waiter's order (add/cancel/amend items) still needs ownership or orders.edit.any.
    // Edit locks and every state rule still apply.
    public async Task<(Order? Order, AppError? Error)> LoadForChangeAsync(int id, CancellationToken cancellationToken, bool counterCombine = false)
    {
        var order = await WithItems().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return (null, AppErrors.NotFound("Order", id));
        }

        var counterMayCombine = counterCombine && _currentUser.HasPermission(Permissions.BillingOperate);
        if (!counterMayCombine && !await CanModifyAsync(order, cancellationToken))
        {
            return (null, AppErrors.Forbidden($"Order {order.OrderNumber} belongs to another waiter. Ask a manager to change it."));
        }

        return await EditLockErrorAsync(order, cancellationToken) is { } locked ? (null, locked) : (order, null);
    }

    public async Task<bool> IsOwnerAsync(Order order, CancellationToken cancellationToken) =>
        order.WaiterId == _currentUser.UserId || await AnyWaiterMayEditAsync(cancellationToken);

    public async Task<Result<OrderDetailDto>> SaveAsync(Order order, CancellationToken cancellationToken)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await ConflictAsync(order.Id, cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            if (PortionErrors.IsPortionGone(ex))
            {
                _db.ChangeTracker.Clear();
                return PortionErrors.NoLongerOffered();
            }

            // Two terminals submitted the same order at once and the loser's kitchen ticket hit the unique ticket
            // number before its row-version check. PostgreSQL has aborted the transaction, so the order cannot be
            // re-read here: answer with the conflict and let the client reload.
            _db.ChangeTracker.Clear();
            return AppErrors.Concurrency("order");
        }
        catch (DomainException ex)
        {
            return new AppError(ex.Code, ex.Message);
        }

        return await GetAsync(order.Id, cancellationToken);
    }

    public async Task<Result<OrderDetailDto>> ConflictAsync(int id, CancellationToken cancellationToken) =>
        AppErrors.Concurrency("order", await GetDetailAsync(id, cancellationToken));

    public async Task<OrderDetailDto?> GetDetailAsync(int id, CancellationToken cancellationToken)
    {
        var detail = await GetAsync(id, cancellationToken);
        return detail.IsSuccess ? detail.Value : null;
    }

    public async Task<Result<OrderDetailDto>> GetAsync(int id, CancellationToken cancellationToken)
    {
        var order = await WithItems().AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", id);
        }

        var waiterName = await WaiterNameAsync(order.WaiterId, cancellationToken);
        var tickets = await _db.KitchenOrders.AsNoTracking().Include(k => k.Items).Where(k => k.OrderId == id).OrderBy(k => k.Id).ToListAsync(cancellationToken);
        var stations = await _db.PreparationStations.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, cancellationToken);
        var bill = await _db.Bills.AsNoTracking()
            .Where(b => b.OrderId == id && b.Status != BillStatus.Voided)
            .OrderBy(b => b.SplitIndex)
            .Select(b => new OrderBillDto
            {
                Id = b.Id,
                BillNumber = b.BillNumber,
                InvoiceNumber = b.InvoiceNumber,
                Status = b.Status,
                PaymentStatus = b.PaymentStatus,
                GrandTotal = b.GrandTotal,
                PaidAmount = b.PaidAmount,
            })
            .FirstOrDefaultAsync(cancellationToken);
        var parentNumber = order.ParentOrderId is { } parentId
            ? await _db.Orders.AsNoTracking().Where(o => o.Id == parentId).Select(o => (int?)o.OrderNumber).FirstOrDefaultAsync(cancellationToken)
            : null;
        return ToDetail(order, waiterName, await CanModifyAsync(order, cancellationToken), tickets, stations) with { Bill = bill, ParentOrderNumber = parentNumber };
    }

    public async Task<OrderSummaryDto?> SummaryAsync(int orderId, CancellationToken cancellationToken)
    {
        var list = await SummariesAsync(_db.Orders.AsNoTracking().Where(o => o.Id == orderId), cancellationToken);
        return list.FirstOrDefault();
    }

    public Task LockAsync(int orderId, CancellationToken cancellationToken) => _db.LockOrderAsync(orderId, cancellationToken);

    public async Task<List<OrderSummaryDto>> SummariesAsync(IQueryable<Order> orders, CancellationToken cancellationToken)
    {
        var list = await Summaries(orders).ToListAsync(cancellationToken);
        return await StampProgressAsync(list.Select(StampSummarySeating).ToList(), cancellationToken);
    }

    // Client UAT 2026-12-09: kitchen, fulfilment and payment state of each listed order, from its tickets and bills. Two grouped
    // queries for the whole page (never one per order).
    private async Task<List<OrderSummaryDto>> StampProgressAsync(List<OrderSummaryDto> list, CancellationToken cancellationToken)
    {
        if (list.Count == 0)
        {
            return list;
        }

        var ids = list.Select(o => o.Id).ToList();
        var tickets = (await _db.KitchenOrders.AsNoTracking()
                .Where(k => ids.Contains(k.OrderId) && k.Status != KitchenOrderStatus.Cancelled)
                .GroupBy(k => new { k.OrderId, k.Status })
                .Select(g => new { g.Key.OrderId, g.Key.Status, Count = g.Count() })
                .ToListAsync(cancellationToken))
            .GroupBy(x => x.OrderId)
            .ToDictionary(g => g.Key, g => new TicketTally(
                g.Where(x => x.Status == KitchenOrderStatus.New).Sum(x => x.Count),
                g.Where(x => x.Status is KitchenOrderStatus.Accepted or KitchenOrderStatus.Preparing).Sum(x => x.Count),
                g.Where(x => x.Status == KitchenOrderStatus.Ready).Sum(x => x.Count),
                g.Where(x => x.Status == KitchenOrderStatus.Completed).Sum(x => x.Count)));
        var bills = await _db.Bills.AsNoTracking()
            .Where(b => ids.Contains(b.OrderId) && b.Status != BillStatus.Voided)
            .GroupBy(b => b.OrderId)
            .Select(g => new
            {
                OrderId = g.Key,
                Bills = g.Count(),
                Unsettled = g.Count(b => b.Status != BillStatus.Settled),
                GrandTotal = g.Sum(b => b.GrandTotal),
                Paid = g.Sum(b => b.PaidAmount),
                Refunded = g.Count(b => b.PaymentStatus == PaymentStatus.Refunded),
            })
            .ToDictionaryAsync(x => x.OrderId, x => new BillTally(x.Bills, x.Unsettled, x.GrandTotal, x.Paid, x.Refunded), cancellationToken);

        return list.Select(o =>
        {
            var t = tickets.GetValueOrDefault(o.Id);
            var b = bills.GetValueOrDefault(o.Id);
            return o with
            {
                KitchenStatus = OrderProgress.Kitchen(t),
                TicketCount = t.Total,
                OpenTicketCount = t.Open,
                ReadyTicketCount = t.Ready,
                FulfillmentState = OrderProgress.Fulfillment(o.Status, t),
                PaymentState = OrderProgress.Payment(o.Status, b),
                BillTotal = b.Bills > 0 ? b.GrandTotal : null,
                PaidAmount = b.PaidAmount,
                BalanceDue = OrderProgress.BalanceDue(o.Status, b),
            };
        }).ToList();
    }

    private static OrderSummaryDto StampSummarySeating(OrderSummaryDto dto)
    {
        // Client UAT 2026-12-16: a party on joined tables is labelled by its chairs per table (as the order detail is); one table keeps the plain numbers.
        var seating = dto.ChairRefs.Select(c => c.TableCode).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()
            ? HotelPOS.Contracts.Floor.SeatingLabel.FromOrder(dto.OrderType, dto.TableCode, dto.BillLetter, dto.ChairRefs)
            : HotelPOS.Contracts.Floor.SeatingLabel.FromOrder(dto.OrderType, dto.TableCode, dto.BillLetter, dto.ChairNumbers);
        return seating.IsEmpty ? dto : dto with { SeatingLabel = Supplemental(seating, dto.ParentOrderId).FormatHeader() };
    }

    // A supplemental order shows the bill letter of the order it follows with a plus ("Bill A+"): same party, new bill (AO3).
    private static HotelPOS.Contracts.Floor.SeatingLabel Supplemental(HotelPOS.Contracts.Floor.SeatingLabel label, int? parentOrderId) =>
        parentOrderId is not null && !string.IsNullOrWhiteSpace(label.BillLetter) ? label with { BillLetter = label.BillLetter + "+" } : label;

    public IQueryable<OrderSummaryDto> Summaries(IQueryable<Order> orders) =>
        orders.Select(o => new OrderSummaryDto
        {
            Id = o.Id,
            ParentOrderId = o.ParentOrderId,
            OrderNumber = o.OrderNumber,
            OrderType = o.OrderType,
            TableId = o.TableId,
            TableCode = o.Table != null ? o.Table.Code : (o.OrderType == OrderType.Takeaway ? "TA-" + o.OrderNumber : (o.OrderType == OrderType.Delivery ? "DL-" + o.OrderNumber : string.Empty)),
            BillLetter = o.BillLetter,
            ChairNumbers = o.OrderChairs.Where(oc => oc.IsActive && oc.Chair != null).OrderBy(oc => oc.Chair!.Number).Select(oc => oc.Chair!.Number).ToList(),
            ChairRefs = o.OrderChairs.Where(oc => oc.IsActive && oc.Chair != null)
                .Select(oc => new HotelPOS.Contracts.Floor.ChairRef(oc.Chair!.Table != null ? oc.Chair.Table.Code : (o.Table != null ? o.Table.Code : string.Empty), oc.Chair.Number)).ToList(),
            CustomerName = o.CustomerName,
            CustomerPhone = o.CustomerPhone,
            WaiterId = o.WaiterId,
            WaiterName = _db.Users.Where(u => u.Id == o.WaiterId).Select(u => u.DisplayName).FirstOrDefault() ?? string.Empty,
            GuestCount = o.GuestCount,
            Status = o.Status,
            ItemCount = o.Items.Where(i => i.Status != OrderItemStatus.Cancelled).Sum(i => i.Quantity),
            ApproxTotal = o.Items.Where(i => i.Status != OrderItemStatus.Cancelled)
                .Sum(i => ((i.UnitPrice + i.Modifiers.Sum(m => m.PriceDelta)) * i.Quantity) + (i.PackagingPerLine ? i.PackagingCharge : 0m)),
            CreatedAtUtc = o.CreatedAt,
            SubmittedAtUtc = o.SubmittedAt,
            ClosedAtUtc = o.ClosedAt ?? o.CancelledAt,
        });

    public Task<string> WaiterNameAsync(int waiterId, CancellationToken cancellationToken) =>
        _db.Users.Where(u => u.Id == waiterId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken)!;

    private async Task<bool> CanModifyAsync(Order order, CancellationToken cancellationToken) =>
        MayEditAny || order.WaiterId == _currentUser.UserId || await AnyWaiterMayEditAsync(cancellationToken);

    private async Task<bool> AnyWaiterMayEditAsync(CancellationToken cancellationToken)
    {
        if (!IsWaiterOnly)
        {
            return false;
        }

        var value = await _db.Settings.AsNoTracking()
            .Where(s => s.Key == SettingKeys.AllowAnyWaiterToEditOrders)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken);
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static OrderDetailDto ToDetail(Order order, string waiterName, bool canModify, IReadOnlyList<KitchenOrder> tickets, IReadOnlyDictionary<int, string> stations)
    {
        var ticketOf = tickets.SelectMany(t => t.Items.Select(i => (i.OrderItemId, Ticket: t))).ToDictionary(x => x.OrderItemId, x => x.Ticket);
        return new OrderDetailDto
        {
            Id = order.Id,
            ParentOrderId = order.ParentOrderId,
            OrderNumber = order.OrderNumber,
            OrderType = order.OrderType,
            TableId = order.TableId,
            TableCode = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, order.Table?.Code),
            BillLetter = order.BillLetter,
            SeatingLabel = HotelPOS.Contracts.Floor.SeatingLabel.FromOrder(
                order.OrderType,
                order.Table?.Code,
                order.BillLetter,
                // Client UAT 2026-12-09 (merged tables): chairs named by their own table, so a joined party reads "Tables T05 + T06".
                order.OrderChairs.Where(oc => oc.IsActive && oc.Chair != null)
                    .Select(oc => new HotelPOS.Contracts.Floor.ChairRef(oc.Chair!.Table?.Code ?? order.Table?.Code ?? string.Empty, oc.Chair.Number)).ToList()) is { IsEmpty: false } sl
                ? Supplemental(sl, order.ParentOrderId).FormatHeader()
                : null,
            CustomerName = order.CustomerName,
            CustomerPhone = order.CustomerPhone,
            DeliveryAddress = order.DeliveryAddress,
            DeliveryNotes = order.DeliveryNotes,
            WaiterId = order.WaiterId,
            WaiterName = waiterName,
            GuestCount = order.GuestCount,
            Notes = order.Notes,
            Status = order.Status,
            CreatedAtUtc = order.CreatedAt,
            SubmittedAtUtc = order.SubmittedAt,
            CancelledAtUtc = order.CancelledAt,
            CancelReason = order.CancelReason,
            Items = order.Items
                .OrderBy(i => i.BatchNumber)
                .ThenBy(i => i.Id)
                .Select(i => new OrderItemDto
                {
                    Id = i.Id,
                    BatchNumber = i.BatchNumber,
                    MenuItemId = i.MenuItemId,
                    ItemName = i.ItemName,
                    PortionId = i.PortionId,
                    PortionName = i.PortionName,
                    PortionQuantity = i.PortionQuantity,
                    PortionUnit = i.PortionUnit,
                    DisplayName = i.DisplayName,
                    UnitPrice = i.UnitPrice,
                    Quantity = i.Quantity,
                    Notes = i.Notes,
                    TaxRatePercent = i.TaxRatePercent,
                    PreparationStationId = i.PreparationStationId,
                    Status = i.Status,
                    IsParcel = i.IsParcel,
                    PackagingCharge = i.PackagingCharge,
                    PackagingPerLine = i.PackagingPerLine,
                    SeatCode = i.SeatCode,
                    ChairId = i.ChairId,
                    ServingChairIds = i.ServingChairIds,
                    ServingChairsLabel = i.ServingChairsLabel,
                    ServingTableId = i.ServingTableId,
                    ServingTableCode = i.ServingTableCode,
                    ChairNumber = i.ChairId is { } cid ? order.OrderChairs.FirstOrDefault(oc => oc.ChairId == cid)?.Chair?.Number : null,
                    Modifiers = i.Modifiers.Select(m => new OrderItemModifierDto(m.ModifierOptionId, m.Name, m.PriceDelta)).ToList(),
                    LineTotal = i.LineTotal,
                    TicketId = ticketOf.GetValueOrDefault(i.Id)?.Id,
                    TicketStatus = ticketOf.GetValueOrDefault(i.Id)?.Status,
                })
                .ToList(),
            Tickets = tickets.Select(t => new OrderTicketDto
            {
                Id = t.Id,
                TicketNumber = t.TicketNumber,
                BatchNumber = t.BatchNumber,
                StationCode = stations.GetValueOrDefault(t.PreparationStationId, string.Empty),
                Status = t.Status,
                SeatCode = t.SeatCode,
            }).ToList(),
            SeatGroups = order.ActiveItems
                .Where(i => !string.IsNullOrWhiteSpace(i.SeatCode))
                .GroupBy(i => i.SeatCode!, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var open = g.Select(i => ticketOf.GetValueOrDefault(i.Id)).Where(t => t is not null && t.Status != KitchenOrderStatus.Cancelled)
                        .Select(t => t!.Status).ToList();
                    return new SeatGroupStatusDto
                    {
                        SeatCode = g.Key,
                        ItemCount = g.Count(),
                        Quantity = g.Sum(i => i.Quantity),
                        KitchenStatus = open.Count == 0 ? null : open.Min(),
                    };
                })
                .ToList(),
            ApproxSubtotal = order.ApproxSubtotal,
            CanModify = canModify && OrderStateMachine.IsActive(order.Status),
            Chairs = order.OrderChairs.Where(oc => oc.IsActive).OrderBy(oc => oc.Chair?.Number ?? int.MaxValue).Select(oc => new HotelPOS.Contracts.Floor.OrderChairDto
            {
                Id = oc.Id,
                OrderId = oc.OrderId,
                ChairId = oc.ChairId,
                ChairNumber = oc.Chair?.Number ?? 0,
                TableId = oc.Chair?.TableId ?? order.TableId ?? 0,
                TableCode = oc.Chair?.Table?.Code ?? order.Table?.Code ?? string.Empty,
                IsActive = oc.IsActive,
                AssignedAtUtc = oc.AssignedAtUtc,
                ReleasedAtUtc = oc.ReleasedAtUtc,
            }).ToList(),
            ChairNumbers = order.OrderChairs.Where(oc => oc.IsActive && oc.Chair != null).Select(oc => oc.Chair!.Number).OrderBy(n => n).ToList(),
            ChairLabels = order.OrderChairs.Where(oc => oc.IsActive && oc.Chair != null)
                .Select(oc => (Table: oc.Chair!.Table?.Code ?? order.Table?.Code ?? string.Empty, oc.Chair.Number))
                .OrderBy(x => x.Table, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Number)
                .Select(x => HotelPOS.Contracts.Floor.ChairDto.LabelFor(x.Table, x.Number)).ToList(),
            LockedByWaiterName = order.LockedByWaiterName,
            RowVersion = RowVersions.Encode(order.RowVersion),
        };
    }
}
