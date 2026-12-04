using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Application.Features.Orders;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing.Commands;

// The guests want more after the bill was requested (AO3, ORD-008): the request is taken back, the order is open for items again
// and a new bill is requested later. Not a reopen: nothing was invoiced and no payment was taken, so no approval is needed.
// Who: the waiter who owns the order (or any waiter when the setting allows it) or the counter (billing.operate), and only while no
// other counter has the bill open; a manager may take over a bill another counter has claimed (audited).
public sealed record WithdrawBillRequestCommand(int OrderId, string Reason, string RowVersion)
    : ICommand<OrderDetailDto>, IRequirePermission, IAuditedCommand, IBusinessDayGuarded
{
    public string Permission => Permissions.OrdersCreate;

    public BusinessDayScope BusinessDayScope => BusinessDayScope.Today;
}

internal sealed class WithdrawBillRequestHandler : ICommandHandler<WithdrawBillRequestCommand, OrderDetailDto>
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;
    private readonly OrderSteps _orders;
    private readonly BillSteps _bills;
    private readonly BillEvents _events;
    private readonly KitchenSync _kitchen;
    private readonly TableEvents _tableEvents;
    private readonly ChairLifecycle _chairs;

    public WithdrawBillRequestHandler(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        IClock clock,
        ICurrentUser currentUser,
        OrderSteps orders,
        BillSteps bills,
        BillEvents events,
        KitchenSync kitchen,
        TableEvents tableEvents,
        ChairLifecycle chairs)
    {
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _clock = clock;
        _currentUser = currentUser;
        _orders = orders;
        _bills = bills;
        _events = events;
        _kitchen = kitchen;
        _tableEvents = tableEvents;
        _chairs = chairs;
    }

    public async Task<Result<OrderDetailDto>> Handle(WithdrawBillRequestCommand command, CancellationToken cancellationToken)
    {
        var reason = command.Reason?.Trim() ?? string.Empty;
        if (reason.Length == 0 || reason.Length > BillingLimits.ReasonMaxLength)
        {
            return AppErrors.Validation("reason", $"Give a reason of up to {BillingLimits.ReasonMaxLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(command.RowVersion))
        {
            return AppErrors.Validation("rowVersion", "The order version is required.");
        }

        var order = await _db.Orders.Include(o => o.Table).Include(o => o.Items).ThenInclude(i => i.Modifiers)
            .FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken);
        if (order is null)
        {
            return AppErrors.NotFound("Order", command.OrderId);
        }

        var isOwner = await _orders.IsOwnerAsync(order, cancellationToken);
        if (!isOwner && !_currentUser.HasPermission(Permissions.BillingOperate))
        {
            return AppErrors.Forbidden($"Order {order.OrderNumber} belongs to another waiter. Ask them, a cashier or a manager to withdraw the bill request.");
        }

        if (order.Status == OrderStatus.Billed)
        {
            return AppErrors.InvoiceFinalized(order.OrderNumber, await _orders.GetDetailAsync(order.Id, cancellationToken));
        }

        if (order.Status != OrderStatus.BillRequested)
        {
            return AppErrors.InvalidState($"Order {order.OrderNumber} has no bill request to withdraw.", await _orders.GetDetailAsync(order.Id, cancellationToken));
        }

        if (!RowVersions.Matches(order.RowVersion, command.RowVersion))
        {
            return await _orders.ConflictAsync(order.Id, cancellationToken);
        }

        var bills = await _db.Bills.Where(b => b.OrderId == order.Id && b.Status != BillStatus.Voided).ToListAsync(cancellationToken);
        if (bills.Count == 0)
        {
            return AppErrors.InvalidState($"Order {order.OrderNumber} has no open bill.", await _orders.GetDetailAsync(order.Id, cancellationToken));
        }

        if (bills.Any(b => b.Status != BillStatus.Open || b.PaidAmount > 0))
        {
            return AppErrors.InvoiceFinalized(order.OrderNumber, await _orders.GetDetailAsync(order.Id, cancellationToken));
        }

        var now = _clock.UtcNow;
        var holder = bills.FirstOrDefault(b => b.IsHeldByOther(_bills.UserId, _currentUser.DeviceId, now));
        string? overriddenHolder = null;
        if (holder is not null)
        {
            if (!_bills.IsManager)
            {
                return AppErrors.BillClaimed(await _bills.HolderAsync(holder, cancellationToken), await _bills.DetailAsync(holder.Id, cancellationToken));
            }

            overriddenHolder = await _bills.HolderAsync(holder, cancellationToken);
        }

        var table = order.Table;
        var tableBefore = table?.Status;
        try
        {
            foreach (var bill in bills)
            {
                bill.Reopen($"Bill request withdrawn: {reason}", now);
            }

            order.ReopenFromBill();
        }
        catch (DomainException ex)
        {
            return new AppError(ex.Code, ex.Message);
        }

        await _chairs.MarkOccupiedOnReopenAsync(order, table, cancellationToken);
        var tickets = await _kitchen.LoadTicketsAsync(order.Id, cancellationToken);
        await _kitchen.RecomputeAsync(order, tickets, table, cancellationToken);
        _audit.Add(AuditActions.OrderBillWithdrawn, nameof(HotelPOS.Domain.Orders.Order), order.Id.ToString(CultureInfo.InvariantCulture), newValues: new
        {
            order.OrderNumber,
            Bills = bills.Select(b => b.BillNumber).ToList(),
            Reason = reason,
            ByOwner = isOwner,
            OverriddenClaimHolder = overriddenHolder,
        });
        foreach (var bill in bills)
        {
            var voided = bill;
            _afterCommit.Enqueue(() => _events.PublishBillUpdatedAsync(voided, BillChangeTypes.Reopened));
        }

        _afterCommit.Enqueue(() => _events.PublishOrderUpdatedAsync(order, OrderChangeTypes.BillReopened));
        if (table is not null && table.Status != tableBefore)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table, order.OrderNumber));
        }

        return await _orders.SaveAsync(order, cancellationToken);
    }
}
