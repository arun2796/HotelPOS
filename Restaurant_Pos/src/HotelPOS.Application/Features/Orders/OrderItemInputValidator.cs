using FluentValidation;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Application.Features.Orders;

// The item lines of create, replace and append.
public sealed class OrderItemInputValidator : AbstractValidator<OrderItemInput>
{
    public OrderItemInputValidator()
    {
        RuleFor(x => x.MenuItemId).GreaterThan(0);
        RuleFor(x => x.Quantity).InclusiveBetween(1, OrderLimits.MaxQuantity);
        RuleFor(x => x.Notes).MaximumLength(OrderLimits.NotesMaxLength);
        RuleFor(x => x.ModifierOptionIds).NotNull();
        RuleFor(x => x.SeatCode).MaximumLength(16);
        RuleFor(x => x.PortionId).GreaterThan(0).When(x => x.PortionId is not null);
        RuleFor(x => x.OrderType)
            .Must(v => string.Equals(v, "dine_in", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "parcel", StringComparison.OrdinalIgnoreCase))
            .When(x => !string.IsNullOrWhiteSpace(x.OrderType))
            .WithMessage("Order item type must be 'dine_in' or 'parcel'.");
    }
}
