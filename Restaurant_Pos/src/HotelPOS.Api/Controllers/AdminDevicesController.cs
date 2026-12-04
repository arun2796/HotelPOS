using HotelPOS.Application.Features.Devices.Commands;
using HotelPOS.Application.Features.Devices.Queries;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Devices;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

[Route("api/admin/devices")]
[Authorize(Policy = Permissions.DevicesManage)]
public sealed class AdminDevicesController : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<ApiResponse<IReadOnlyList<DeviceDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ListDevicesQuery(), cancellationToken));

    // Final gap closure (SEC-001): which active terminals are enrolled, so the owner can decide when to turn credential enforcement on. Read-only.
    [HttpGet("credential-readiness")]
    [ProducesResponseType<ApiResponse<DeviceCredentialReadinessDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CredentialReadiness(CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetDeviceCredentialReadinessQuery(), cancellationToken));

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ApiResponse<DeviceDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetDeviceQuery(id), cancellationToken));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, UpdateDeviceRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new UpdateDeviceCommand(id, request), cancellationToken), "Device updated.");

    [HttpPost("{id:guid}/deactivate")]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new DeactivateDeviceCommand(id), cancellationToken), "Device deactivated.");

    [HttpPost("{id:guid}/activate")]
    public async Task<IActionResult> Activate(Guid id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ActivateDeviceCommand(id), cancellationToken), "Device activated.");

    // Phase 12 (SEC-001): clear the terminal's device secret; it re-enrols (and gets a new secret) at its next sign-in.
    [HttpPost("{id:guid}/reset-secret")]
    public async Task<IActionResult> ResetSecret(Guid id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ResetDeviceSecretCommand(id), cancellationToken), "Device secret reset. The terminal enrols again at its next sign-in.");
}
