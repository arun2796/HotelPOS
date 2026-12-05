using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing.Commands;

// Sends an order's bill to the counter. Waiters and the cashier desk: the endpoint gates by role, there is no
// permission for it; a waiter may only request the bill of their own order unless any waiter may edit orders.
public sealed record RequestBillCommand(int OrderId, bool SplitBySeat = false, Guid? RequestKey = null) : ICommand<BillDetailDto>, IAuditedCommand, IBusinessDayGuarded
{
    public BusinessDayScope BusinessDayScope => BusinessDayScope.Today;
}

internal sealed class RequestBillHandler : ICommandHandler<RequestBillCommand, BillDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly TableOccupancyService _occupancy;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly BillSteps _bills;
    private readonly BillEvents _events;
    private readonly TableEvents _tableEvents;
    private readonly ChairLifecycle _chairs;

    public RequestBillHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        BillSteps bills,
        BillEvents events,
        TableEvents tableEvents,
        ChairLifecycle chairs,
        TableOccupancyService occupancy)
    {
        _occupancy = occupancy;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _bills = bills;
        _events = events;
        _tableEvents = tableEvents;
        _chairs = chairs;
    }

    public async Task<Result<BillDetailDto>> Handle(RequestBillCommand command, CancellationToken cancellationToken)
    {
        var orderId = command.OrderId;
        var requestKey = command.RequestKey is { } rk && rk != Guid.Empty ? rk : (Guid?)null;
        if (requestKey is { } key)
        {
            var matched = await _db.Bills.AsNoTracking()
                .Where(b => b.RequestKey == key && b.SplitIndex == 0)
                .Select(b => new { b.Id, b.OrderId, b.RequestSplitBySeat })
                .FirstOrDefaultAsync(cancellationToken);
            if (matched is not null)
            {
                if (matched.OrderId != orderId || (matched.RequestSplitBySeat ?? false) != command.SplitBySeat)
                {
                    return new HotelPOS.Application.Common.Results.AppError(
                        HotelPOS.Contracts.Common.ErrorCodes.IdempotencyKeyReused,
                        "This request key was already used for a different bill request.");
                }

                return (await _bills.DetailAsync(matched.Id, cancellationToken))!;
            }
        }

        var order = await _db.Orders.Include(o => o.Table).Include(o => o.Items).ThenInclude(i => i.Modifiers)
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", orderId);
        }

        if (_bills.IsWaiterOnly && order.WaiterId != _bills.UserId && !await _db.BoolSettingAsync(SettingKeys.AllowAnyWaiterToEditOrders, false, cancellationToken))
        {
            return AppErrors.Forbidden($"Order {order.OrderNumber} belongs to another waiter. Ask them or a manager to request the bill.");
        }

        var existing = await _db.Bills.AsNoTracking()
            .Where(b => b.OrderId == orderId && b.Status != BillStatus.Voided)
            .Select(b => (int?)b.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is { } existingId)
        {
            return AppErrors.InvalidState($"The bill for order {order.OrderNumber} was already requested.", await _bills.DetailAsync(existingId, cancellationToken));
        }

        var table = order.Table;
        var tableCode = OrderChannels.TableLabel(order.OrderType, order.OrderNumber, table?.Code);
        var now = _clock.UtcNow;
        Bill bill;
        try
        {
            order.RequestBill(now, await _db.BoolSettingAsync(SettingKeys.AllowBillBeforeReady, false, cancellationToken));
            // HSN/SAC is frozen on the bill line now (BIL-007, RPT-006): the menu code, else the restaurant default SAC.
            var menuIds = order.ActiveItems.Select(i => i.MenuItemId).Distinct().ToList();
            var hsnByMenuItem = await _db.MenuItems.AsNoTracking().Where(m => menuIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.HsnSac, cancellationToken);
            var defaultSac = (await _db.SettingAsync(SettingKeys.DefaultSacCode, cancellationToken))?.Trim();
            var lines = order.ActiveItems
                .OrderBy(i => i.BatchNumber).ThenBy(i => i.Id)
                .Select(i => new BillLineInput(
                    i.Id,
                    i.ItemName,
                    i.Quantity,
                    i.UnitPrice,
                    i.Modifiers.Sum(m => m.PriceDelta),
                    i.TaxRatePercent,
                    false,
                    i.SeatCode,
                    i.PortionName,
                    i.PortionQuantity,
                    i.PortionUnit,
                    i.IsParcel,
                    i.PackagingCharge,
                    i.Modifiers.Count == 0 ? null : string.Join(", ", i.Modifiers.Select(m => m.Name)),
                    hsnByMenuItem.GetValueOrDefault(i.MenuItemId) ?? (string.IsNullOrEmpty(defaultSac) ? null : defaultSac),
                    PackagingPerLine: i.PackagingPerLine))
                .ToList();
            bill = new Bill(order, tableCode, lines, await _bills.RoundOffAsync(cancellationToken), requestKey, command.SplitBySeat);
            var activeChairs = await _db.OrderChairs.AsNoTracking()
                .Where(oc => oc.OrderId == order.Id && oc.IsActive)
                .OrderBy(oc => oc.Chair!.Number)
                .Select(oc => oc.Chair!.Number)
                .ToListAsync(cancellationToken);
            bill.StampSeatingLabel(order.OrderType, table?.Code, order.BillLetter, activeChairs);
        }
        catch (DomainException ex)
        {
            return new AppError(ex.Code, ex.Message);
        }

        if (table != null)
        {
            await _occupancy.RecomputeAsync(table, cancellationToken);
        }

        await _chairs.MarkAwaitingBillAsync(order, table, cancellationToken);

        _db.Bills.Add(bill);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AppErrors.Concurrency("order");
        }
        catch (DbUpdateException)
        {
            if (requestKey is { } retryKey)
            {
                var recoveredId = await _db.Bills.AsNoTracking()
                    .Where(b => b.RequestKey == retryKey && b.SplitIndex == 0 && b.OrderId == orderId)
                    .Select(b => (int?)b.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (recoveredId is { } idFound)
                {
                    return (await _bills.DetailAsync(idFound, cancellationToken))!;
                }
            }

            var liveId = await _db.Bills.AsNoTracking()
                .Where(b => b.OrderId == orderId && b.Status != BillStatus.Voided)
                .Select(b => (int?)b.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (liveId is { } existingLiveId)
            {
                return AppErrors.InvalidState($"The bill for order {order.OrderNumber} was already requested.", await _bills.DetailAsync(existingLiveId, cancellationToken));
            }

            throw;
        }

        // Guests seated apart (seats 1 and 2 together, seat 3, seat 4): one bill for each seat group, ready at the counter
        // at once. The first group keeps this bill (A); the rest become B, C ...
        var seatBills = new List<Bill>();
        if (command.SplitBySeat)
        {
            var groups = bill.Items.GroupBy(i => i.SeatCode ?? string.Empty)
                .OrderBy(g => g.Key.Length == 0 ? 1 : 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            if (groups.Count >= 2 && groups.Count <= BillParts.MaxParts)
            {
                var roundOff = await _bills.RoundOffAsync(cancellationToken);
                var part = 0;
                try
                {
                    foreach (var group in groups.Skip(1))
                    {
                        var sibling = bill.SplitOff(group.Select(i => i.Id).ToList(), ++part, roundOff);
                        sibling.LabelPart(tableCode, sibling.SplitIndex);
                        var siblingChairs = await _db.OrderChairs.AsNoTracking()
                            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
                            .OrderBy(oc => oc.Chair!.Number)
                            .Select(oc => oc.Chair!.Number)
                            .ToListAsync(cancellationToken);
                        sibling.StampSeatingLabel(order.OrderType, table?.Code, order.BillLetter, siblingChairs);
                        _db.Bills.Add(sibling);
                        seatBills.Add(sibling);
                    }

                    bill.LabelPart(tableCode, 0);
                    await _db.SaveChangesAsync(cancellationToken);
                }
                catch (DomainException ex)
                {
                    return new AppError(ex.Code, ex.Message);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return AppErrors.Concurrency("order");
                }
            }
        }

        _audit.Add(AuditActions.BillRequested, nameof(Bill), bill.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { bill.BillNumber, order.OrderNumber, Table = tableCode, bill.GrandTotal, SeatBills = seatBills.Count });
        _afterCommit.Enqueue(() => _events.PublishRequestedAsync(bill, order, bill.TableCode));
        foreach (var sibling in seatBills)
        {
            var seatBill = sibling;
            _afterCommit.Enqueue(() => _events.PublishRequestedAsync(seatBill, order, seatBill.TableCode));
        }
        if (table != null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table, order.OrderNumber));
        }
        _afterCommit.Enqueue(() => _events.PublishOrderUpdatedAsync(order, OrderChangeTypes.BillRequested));
        return await _bills.GetAsync(bill.Id, cancellationToken);
    }
}
