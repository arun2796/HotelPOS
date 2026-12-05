using HotelPOS.Api.Common;
using HotelPOS.Application.Features.Kitchen.Commands;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

[Route("api/kitchen/orders")]
[Authorize]
public sealed class KitchenController : ApiControllerBase
{

    [HttpGet]
    [Authorize(Policy = Permissions.KitchenView)]
    [ProducesResponseType<ApiResponse<KitchenTicketListDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] KitchenTicketQuery query, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ListKitchenTicketsQuery(query), cancellationToken));

    [HttpGet("completed")]
    [Authorize(Policy = Permissions.KitchenView)]
    [ProducesResponseType<ApiResponse<KitchenTicketListDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Completed([FromQuery] DateOnly? date, [FromQuery] bool pickedByMe, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ListCompletedKitchenTicketsQuery(date, pickedByMe), cancellationToken));

    [HttpGet("{ticketId:int}")]
    [Authorize(Policy = PermissionPolicies.KitchenTicketRead)]
    [ProducesResponseType<ApiResponse<KitchenTicketDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetKitchenTicketQuery(ticketId), cancellationToken));

    // KIT-006: the CANCEL / AMEND slips of the ticket (same audience as the ticket read).
    [HttpGet("{ticketId:int}/amendments")]
    [Authorize(Policy = PermissionPolicies.KitchenTicketRead)]
    [ProducesResponseType<ApiResponse<List<KitchenAmendmentDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Amendments(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetKitchenTicketAmendmentsQuery(ticketId), cancellationToken));

    [HttpPost("{ticketId:int}/accept")]
    [Authorize(Policy = Permissions.KitchenOperate)]
    public async Task<IActionResult> Accept(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new AcceptKitchenTicketCommand(ticketId), cancellationToken));

    [HttpPost("{ticketId:int}/start")]
    [Authorize(Policy = Permissions.KitchenOperate)]
    public async Task<IActionResult> Start(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new StartKitchenTicketCommand(ticketId), cancellationToken));

    [HttpPost("{ticketId:int}/ready")]
    [Authorize(Policy = Permissions.KitchenOperate)]
    public async Task<IActionResult> Ready(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new MarkKitchenTicketReadyCommand(ticketId), cancellationToken));

    // The kitchen screen's one-tap "Served": the cook gives the Ready food out and clears the ticket (kitchen.operate; never Admin).
    [HttpPost("{ticketId:int}/serve")]
    [Authorize(Policy = Permissions.KitchenOperate)]
    public async Task<IActionResult> Serve(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ServeKitchenTicketCommand(ticketId), cancellationToken));

    [HttpPost("{ticketId:int}/complete")]
    [Authorize(Policy = Permissions.KitchenPickup)]
    public async Task<IActionResult> Complete(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new CompleteKitchenTicketCommand(ticketId), cancellationToken));

    [HttpPost("{ticketId:int}/pickup")]
    [Authorize(Policy = Permissions.KitchenPickup)]
    public async Task<IActionResult> Pickup(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new CompleteKitchenTicketCommand(ticketId), cancellationToken));

    // KIT-005: the reason travels in the body. A body-less call from a pre-Phase-8 client still works and is audited with
    // LegacyRecallReason (ruling in evidence/p8-notes.md).
    [HttpPost("{ticketId:int}/recall")]
    [Authorize(Policy = Permissions.KitchenRecall)]
    public async Task<IActionResult> Recall(
        int ticketId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RecallRequest? input,
        CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(
            new RecallKitchenTicketCommand(ticketId, input ?? new RecallRequest { Reason = RecallRequest.LegacyReason }),
            cancellationToken));

    // KIT-004 / BD-05: takeaway or delivery food handed to the customer or rider at the counter.
    [HttpPost("{ticketId:int}/handover")]
    [Authorize(Policy = Permissions.KitchenHandover)]
    public async Task<IActionResult> Handover(
        int ticketId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] HandoverRequest? input,
        CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new HandoverKitchenTicketCommand(ticketId, input ?? new HandoverRequest()), cancellationToken));
}
