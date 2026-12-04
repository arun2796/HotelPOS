using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Results;
using HotelPOS.Contracts.Kitchen;

namespace HotelPOS.Application.Features.Kitchen.Queries;

// KIT-006: the CANCEL / AMEND slips of one ticket, oldest first. Same audience as the ticket read: the endpoint gates by policy
// (kitchen.view or kitchen.pickup), there is no single permission for it.
public sealed record GetKitchenTicketAmendmentsQuery(int Id) : IQuery<List<KitchenAmendmentDto>>;

internal sealed class GetKitchenTicketAmendmentsHandler : IQueryHandler<GetKitchenTicketAmendmentsQuery, List<KitchenAmendmentDto>>
{
    private readonly KitchenTickets _tickets;

    public GetKitchenTicketAmendmentsHandler(KitchenTickets tickets)
    {
        _tickets = tickets;
    }

    public Task<Result<List<KitchenAmendmentDto>>> Handle(GetKitchenTicketAmendmentsQuery request, CancellationToken cancellationToken) =>
        _tickets.GetAmendmentsAsync(request.Id, cancellationToken);
}
