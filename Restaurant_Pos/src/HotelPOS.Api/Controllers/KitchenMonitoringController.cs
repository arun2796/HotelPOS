using HotelPOS.Api.Common;
using HotelPOS.Application.Features.Kitchen.Queries;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

// Phase 49: the manager's read-only view of the pass (per-station load, delays, uncollected food, today's throughput).
[Route("api/kitchen/monitoring")]
[Authorize]
public sealed class KitchenMonitoringController : ApiControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.ReportsView)]
    [ProducesResponseType<ApiResponse<KitchenMonitoringDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetKitchenMonitoringQuery(), cancellationToken));
}
