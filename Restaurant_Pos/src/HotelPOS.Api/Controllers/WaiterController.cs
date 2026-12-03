using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

/// <summary>Phase 7: waiter workspace reads. Same role set as taking orders; every list is the caller's own.</summary>
[Route("api/waiter")]
[Authorize(Roles = Roles.Admin + "," + Roles.Manager + "," + Roles.Waiter)]
public sealed class WaiterController : ApiControllerBase
{
    [HttpGet("home")]
    [ProducesResponseType<ApiResponse<WaiterHomeDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Home(CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetWaiterHomeQuery(), cancellationToken));

    [HttpGet("frequent-items")]
    [ProducesResponseType<ApiResponse<IReadOnlyList<FrequentItemDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> FrequentItems(CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetFrequentItemsQuery(), cancellationToken));
}
