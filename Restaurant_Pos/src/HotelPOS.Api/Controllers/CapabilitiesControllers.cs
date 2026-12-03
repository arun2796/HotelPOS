using HotelPOS.Application.Features.Security.Queries;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

// Phase 12 (SEC-008, RL6): what the caller may do with one order / bill right now. In their own file so the order and billing
// controllers (edited by other phases) are not touched.
[Route("api/orders")]
[Authorize]
public sealed class OrderCapabilitiesController : ApiControllerBase
{
    // Same visibility as GET api/orders/{id}: any signed-in role; a waiter sees only orders they may read.
    [HttpGet("{id:int}/capabilities")]
    [ProducesResponseType<ApiResponse<CapabilitiesDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetOrderCapabilitiesQuery(id), cancellationToken));
}

[Route("api/bills")]
[Authorize]
public sealed class BillCapabilitiesController : ApiControllerBase
{
    [HttpGet("{id:int}/capabilities")]
    [Authorize(Policy = Permissions.BillsView)]
    [ProducesResponseType<ApiResponse<CapabilitiesDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetBillCapabilitiesQuery(id), cancellationToken));
}
