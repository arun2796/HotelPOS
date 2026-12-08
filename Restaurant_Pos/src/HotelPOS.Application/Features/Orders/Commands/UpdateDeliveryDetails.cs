using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Application.Features.Orders.Commands;

// UAT-03 (owner trial 2026-12-08): the customer of a delivery that exists is changed here, by its waiter or a manager, and only while the
// order is not billed: the bill and the delivery slip are printed from these details. Adding items never touches them.
public sealed record UpdateDeliveryDetailsCommand(int OrderId, UpdateDeliveryDetailsRequest Request)
    : ICommand<OrderDetailDto>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

internal sealed class UpdateDeliveryDetailsHandler : ICommandHandler<UpdateDeliveryDetailsCommand, OrderDetailDto>
{
    private readonly IAuditTrail _audit;
    private readonly OrderSteps _orders;

    public UpdateDeliveryDetailsHandler(IAuditTrail audit, OrderSteps orders)
    {
        _audit = audit;
        _orders = orders;
    }

    public async Task<Result<OrderDetailDto>> Handle(UpdateDeliveryDetailsCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        if (string.IsNullOrWhiteSpace(request.CustomerName) || string.IsNullOrWhiteSpace(request.CustomerPhone) || string.IsNullOrWhiteSpace(request.DeliveryAddress))
        {
            return AppErrors.Validation("customerName", "Customer name, phone and delivery address are required for delivery.");
        }

        if (request.CustomerName.Trim().Length > OrderLimits.CustomerNameMaxLength
            || request.CustomerPhone.Trim().Length > OrderLimits.CustomerPhoneMaxLength
            || request.DeliveryAddress.Trim().Length > OrderLimits.DeliveryAddressMaxLength
            || (request.DeliveryNotes?.Trim().Length ?? 0) > OrderLimits.NotesMaxLength)
        {
            return AppErrors.Validation("customerName", "A delivery detail is too long.");
        }

        var (order, error) = await _orders.LoadForChangeAsync(command.OrderId, cancellationToken);
        if (error is not null)
        {
            return error;
        }

        if (order!.OrderType != OrderType.Delivery)
        {
            return AppErrors.BusinessRule($"Order {order.OrderNumber} is not a delivery.");
        }

        if (order.Status is OrderStatus.Billed or OrderStatus.Paid or OrderStatus.Completed or OrderStatus.Cancelled)
        {
            return AppErrors.InvalidState($"Order {order.OrderNumber} is {order.Status}: its bill carries the customer, so the details can no longer change.");
        }

        var before = new { order.CustomerName, order.CustomerPhone, order.DeliveryAddress, order.DeliveryNotes };
        order.UpdateDeliveryDetails(request.CustomerName, request.CustomerPhone, request.DeliveryAddress, request.DeliveryNotes);
        _audit.Add(AuditActions.OrderDeliveryDetailsChanged, nameof(Order), order.Id.ToString(), oldValues: before,
            newValues: new { order.OrderNumber, order.CustomerName, order.CustomerPhone, order.DeliveryAddress, order.DeliveryNotes });
        return await _orders.SaveAsync(order, cancellationToken);
    }
}
