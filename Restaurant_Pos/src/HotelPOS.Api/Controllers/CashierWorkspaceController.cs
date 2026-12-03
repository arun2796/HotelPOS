using HotelPOS.Application.Features.Billing.Queries;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

/// <summary>Phase 9: the cashier workspace's read-only extra destinations (active and held orders, counter pickups).</summary>
[Route("api/cashier")]
[Authorize(Roles = Roles.Admin + "," + Roles.Manager + "," + Roles.Cashier)]
public sealed class CashierWorkspaceController : ApiControllerBase
{
    [HttpGet("workspace")]
    [ProducesResponseType<ApiResponse<CashierWorkspaceDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Workspace(CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetCashierWorkspaceQuery(), cancellationToken));
}
