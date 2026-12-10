using HotelPOS.Api.Common;
using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Orders.Commands;
using HotelPOS.Application.Features.Orders.Queries;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

[Route("api/orders")]
[Authorize]
public sealed class OrdersController : ApiControllerBase
{
    [HttpPost]
    [Idempotent]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateOrderRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new CreateOrderCommand(request, RequestIdempotencyKey), cancellationToken), StatusCodes.Status201Created,
            request.Submit ? "Order sent to the kitchen." : "Draft saved.");

    [HttpGet]
    [ProducesResponseType<ApiResponse<PagedResult<OrderSummaryDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] OrderQuery query, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ListOrdersQuery(query), cancellationToken));

    [HttpGet("active")]
    [ProducesResponseType<ApiResponse<IReadOnlyList<OrderSummaryDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Active(CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ListActiveOrdersQuery(), cancellationToken));

    // The order created (or appended to) with this Idempotency-Key: how a client learns whether a send whose reply was lost succeeded.
    [HttpGet("by-key/{key:guid}")]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByKey(Guid key, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetOrderByKeyQuery(key), cancellationToken));

    [HttpGet("{id:int}")]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetOrderQuery(id), cancellationToken));

    [HttpPut("{id:int}")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(int id, UpdateOrderRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new UpdateOrderCommand(id, request), cancellationToken), message: "Order updated.");

    [HttpPut("{id:int}/items")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReplaceItems(int id, ReplaceOrderItemsRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ReplaceOrderItemsCommand(id, request), cancellationToken), message: "Draft saved.");

    [HttpPost("{id:int}/submit")]
    [Idempotent(KeyOptional = true)]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Submit(int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new SubmitOrderCommand(id), cancellationToken), message: "Order sent to the kitchen.");

    [HttpPost("{id:int}/items")]
    [Idempotent]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AppendItems(int id, AppendOrderItemsRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new AppendOrderItemsCommand(id, request, RequestIdempotencyKey), cancellationToken), message: "Items sent to the kitchen.");

    // AO3: the guests want more after the bill was requested: take the request back, then add items (WITHDRAW_BILL_FIRST names this route).
    [HttpPost("{id:int}/withdraw-bill")]
    [Idempotent(KeyOptional = true)]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> WithdrawBill(int id, WithdrawBillRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new WithdrawBillRequestCommand(id, request.Reason, request.RowVersion), cancellationToken), message: "Bill request withdrawn.");

    // AO3: more items for a paid or part paid order: a new order linked to it (ORDER_PAID names this route).
    [HttpPost("{id:int}/supplemental")]
    [Idempotent]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateSupplemental(int id, AppendOrderItemsRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new CreateSupplementalOrderCommand(id, request, RequestIdempotencyKey), cancellationToken), StatusCodes.Status201Created, "Items sent to the kitchen on a supplemental order.");

    // KIT-003: optional body { ticketIds }; no body keeps "every ready ticket". Waiter (owner) or Manager only (PickupPolicy).
    [HttpPost("{id:int}/serve")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [Authorize(Policy = Permissions.KitchenPickup)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Serve(
        int id,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] ServeOrderRequest? input,
        CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ServeOrderCommand(id, input), cancellationToken), message: "Served.");

    // ORD-006 / ORD-007 / KIT-006: cancel, reduce, re-note or drop options on a line already with the kitchen; prints a
    // CANCEL / AMEND slip at the station (PRN-005).
    [HttpPost("{id:int}/items/{itemId:int}/amend")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AmendItem(int id, int itemId, AmendItemRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new AmendOrderItemCommand(id, itemId, request), cancellationToken), message: "Kitchen told.");

    [HttpPost("{id:int}/items/{itemId:int}/cancel")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelItem(int id, int itemId, CancelOrderItemRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new CancelOrderItemCommand(id, itemId, request), cancellationToken), message: "Item cancelled.");

    [HttpPost("{id:int}/cancel")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(int id, CancelOrderRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new CancelOrderCommand(id, request), cancellationToken), message: "Order cancelled.");

    [HttpPost("{id:int}/transfer")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Transfer(int id, TransferOrderRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new TransferOrderCommand(id, request), cancellationToken), message: "Order reassigned.");

    [HttpPost("{id:int}/chairs")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AssignChairs(int id, HotelPOS.Contracts.Floor.AssignOrderChairsRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new AssignOrderChairsCommand(id, request), cancellationToken), message: "Chairs assigned.");

    [HttpPost("{id:int}/departed")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkDeparted(int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new MarkGroupDepartedCommand(id), cancellationToken), message: "Group marked as departed.");

    // UAT-03: Edit details of a delivery that exists (its waiter or a manager, until it is billed).
    [HttpPut("{id:int}/delivery-details")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateDeliveryDetails(int id, UpdateDeliveryDetailsRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new UpdateDeliveryDetailsCommand(id, request), cancellationToken), message: "Delivery details updated.");

    [HttpPost("{id:int}/chairs/change")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangeChairs(int id, HotelPOS.Contracts.Floor.ChangeOrderChairsRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ChangeOrderChairsCommand(id, request.AddChairIds, request.RemoveChairIds, request.Reason, request.RowVersion, request.GuestCount), cancellationToken), message: "Chairs changed.");

    [HttpPost("{id:int}/split")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<HotelPOS.Contracts.Floor.SplitOrderResponseDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Split(int id, HotelPOS.Contracts.Floor.SplitOrderRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new SplitOrderCommand(id, request), cancellationToken), message: "Order split.");

    // BD-27: kept for one release as a wrapper over consolidation (same safety rules), then 410. Use consolidation-preview + consolidate.
    [HttpPost("merge")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Merge(HotelPOS.Contracts.Floor.MergeOrdersRequest request, CancellationToken cancellationToken)
    {
        Response.Headers["Deprecation"] = "true";
        return FromResult(await Sender.Send(new MergeOrdersCommand(request), cancellationToken), message: "Orders merged.");
    }

    // What combining orders would do, before it is done (MT7).
    [HttpGet("consolidation-preview")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<ConsolidationPreviewDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ConsolidationPreview([FromQuery] int targetOrderId, [FromQuery] int[] sourceOrderIds, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new HotelPOS.Application.Features.Orders.Queries.GetConsolidationPreviewQuery(targetOrderId, sourceOrderIds), cancellationToken));

    [HttpPost("consolidate")]
    [Idempotent]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Consolidate(ConsolidateOrdersRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ConsolidateOrdersCommand(request.TargetOrderId, request.SourceOrderIds, request.RowVersions, request.Reason, RequireRowVersions: true), cancellationToken), message: "Orders combined.");

    [HttpPost("{id:int}/move")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Move(int id, HotelPOS.Contracts.Floor.MoveOrderRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new MoveOrderCommand(id, request), cancellationToken), message: "Order moved.");

    [HttpPost("{id:int}/lock")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Lock(int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new AcquireOrderLockCommand(id), cancellationToken), message: "Order locked for editing.");

    [HttpPost("{id:int}/unlock")]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<OrderDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Unlock(int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new ReleaseOrderLockCommand(id), cancellationToken), message: "Order lock released.");

    [HttpPost("{id:int}/request-bill")]
    [HttpPost("{id:int}/bill")]
    [Idempotent]
    [Authorize(Policy = Permissions.OrdersCreate)]
    [ProducesResponseType<ApiResponse<BillDetailDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestBill(int id, [FromQuery] bool splitBySeat = false, CancellationToken cancellationToken = default)
    {
        var key = Guid.TryParse(Request.Headers[PosHeaders.IdempotencyKey], out var parsed) && parsed != Guid.Empty
            ? parsed
            : (Guid?)null;
        return FromResult(await Sender.Send(new RequestBillCommand(id, splitBySeat, key), cancellationToken), message: "Bill sent to the counter.");
    }
}
