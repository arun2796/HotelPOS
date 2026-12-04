using FluentValidation;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using MediatR;

namespace HotelPOS.Application.Features.Orders.Commands;

// BD-27: the old POST api/orders/merge, kept for one release as a thin wrapper over ConsolidateOrdersCommand with the same safety rules
// (owner or manager of both orders, no drafts, nothing billed or paid, kitchen tickets kept, no second stock call). It never carried row
// versions, so none are required; the reason is a fixed one. New callers use /api/orders/consolidate with the preview.
public sealed record MergeOrdersCommand(MergeOrdersRequest Input)
    : ICommand<OrderDetailDto>, IHasInput<MergeOrdersRequest>, IRequirePermission, IAuditedCommand
{
    public string Permission => Permissions.OrdersCreate;
}

public sealed class MergeOrdersRequestValidator : AbstractValidator<MergeOrdersRequest>
{
    public MergeOrdersRequestValidator()
    {
        RuleFor(x => x.TargetOrderId).GreaterThan(0);
        RuleFor(x => x.SourceOrderId).GreaterThan(0).NotEqual(x => x.TargetOrderId);
    }
}

internal sealed class MergeOrdersHandler : ICommandHandler<MergeOrdersCommand, OrderDetailDto>
{
    private readonly ISender _sender;

    public MergeOrdersHandler(ISender sender)
    {
        _sender = sender;
    }

    public Task<Result<OrderDetailDto>> Handle(MergeOrdersCommand command, CancellationToken cancellationToken) =>
        _sender.Send(
            new ConsolidateOrdersCommand(
                command.Input.TargetOrderId,
                new[] { command.Input.SourceOrderId },
                new Dictionary<int, string>(),
                "Merged with the old merge route"),
            cancellationToken);
}
