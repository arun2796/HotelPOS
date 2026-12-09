using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Desktop.Services.Api;

public interface IOrdersApi
{
    Task<ApiResult<OrderDetailDto>> CreateAsync(CreateOrderRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> GetAsync(int id, CancellationToken cancellationToken = default);

    // Phase 12 (SEC-008): what the signed-in user may do with this order now (server-computed).
    Task<ApiResult<HotelPOS.Contracts.Security.CapabilitiesDto>> GetCapabilitiesAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>The order a send with this Idempotency-Key created or appended to (not found when the server never saw it): "did my send arrive?" (RT-001).</summary>
    Task<ApiResult<OrderDetailDto>> GetByKeyAsync(Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<List<OrderSummaryDto>>> GetActiveAsync(CancellationToken cancellationToken = default);

    // Client UAT 2026-12-09: paged orders by scope (Active / History), channel, owner and search.
    Task<ApiResult<HotelPOS.Contracts.Common.PagedResult<OrderSummaryDto>>> ListAsync(OrderQuery query, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ReplaceItemsAsync(int id, ReplaceOrderItemsRequest request, CancellationToken cancellationToken = default);

    // With the key a retry after a lost answer is replayed by the server (ORD-009).
    Task<ApiResult<OrderDetailDto>> SubmitAsync(int id, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>Takes a bill request back so items can be added again (AO3); RowVersion is the order version the screen saw.</summary>
    Task<ApiResult<OrderDetailDto>> WithdrawBillAsync(int id, WithdrawBillRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>New items for a paid (or part paid) order: a supplemental order billed on its own ("Bill A+"); the key is required.</summary>
    Task<ApiResult<OrderDetailDto>> CreateSupplementalAsync(int id, AppendOrderItemsRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> AppendItemsAsync(int id, AppendOrderItemsRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> CancelAsync(int id, CancelOrderRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> TransferAsync(int id, TransferOrderRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ServeAsync(int id, CancellationToken cancellationToken = default);

    // KIT-003: pick up only the listed ready tickets (waiter who owns the order, or Manager).
    Task<ApiResult<OrderDetailDto>> ServeAsync(int id, IReadOnlyList<int> ticketIds, CancellationToken cancellationToken = default);

    // ORD-006 / ORD-007: cancel, reduce, re-note or drop options on a line already with the kitchen; the station prints a CANCEL / AMEND slip.
    Task<ApiResult<OrderDetailDto>> AmendItemAsync(int id, int itemId, AmendItemRequest request, CancellationToken cancellationToken = default);

    // Phase 4: the group has paid and left (frees only its chairs); one chair of a group is given up (guest left early).
    Task<ApiResult<OrderDetailDto>> MarkDepartedAsync(int id, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ChangeChairsAsync(int id, HotelPOS.Contracts.Floor.ChangeOrderChairsRequest request, CancellationToken cancellationToken = default);

    // Phase 5 (MT7): what combining active orders would do, then do it with the versions the screen saw.
    Task<ApiResult<ConsolidationPreviewDto>> GetConsolidationPreviewAsync(int targetOrderId, IReadOnlyList<int> sourceOrderIds, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ConsolidateAsync(ConsolidateOrdersRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<KitchenTicketDto>> ConfirmTicketPickupAsync(int ticketId, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> CancelItemAsync(int id, int itemId, CancelOrderItemRequest request, CancellationToken cancellationToken = default);

    // splitBySeat: one bill for each seat group of the table (A, B, C ...).
    Task<ApiResult<BillDetailDto>> RequestBillAsync(int id, Guid idempotencyKey, CancellationToken cancellationToken = default, bool splitBySeat = false);

    Task<ApiResult<BillDetailDto>> GetBillAsync(int billId, CancellationToken cancellationToken = default);
}

public sealed class OrdersApi : IOrdersApi
{
    private readonly IApiClient _api;

    public OrdersApi(IApiClient api)
    {
        _api = api;
    }

    public Task<ApiResult<OrderDetailDto>> CreateAsync(CreateOrderRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>("api/orders", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<HotelPOS.Contracts.Security.CapabilitiesDto>> GetCapabilitiesAsync(int id, CancellationToken cancellationToken = default) =>
        _api.GetAsync<HotelPOS.Contracts.Security.CapabilitiesDto>($"api/orders/{id}/capabilities", cancellationToken);

    public Task<ApiResult<OrderDetailDto>> GetAsync(int id, CancellationToken cancellationToken = default) =>
        _api.GetAsync<OrderDetailDto>($"api/orders/{id}", cancellationToken);

    public Task<ApiResult<OrderDetailDto>> GetByKeyAsync(Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.GetAsync<OrderDetailDto>($"api/orders/by-key/{idempotencyKey}", cancellationToken);

    public Task<ApiResult<List<OrderSummaryDto>>> GetActiveAsync(CancellationToken cancellationToken = default) =>
        _api.GetAsync<List<OrderSummaryDto>>("api/orders/active", cancellationToken);

    public Task<ApiResult<HotelPOS.Contracts.Common.PagedResult<OrderSummaryDto>>> ListAsync(OrderQuery query, CancellationToken cancellationToken = default) =>
        _api.GetAsync<HotelPOS.Contracts.Common.PagedResult<OrderSummaryDto>>(OrderQueryString.For(query), cancellationToken);

    public Task<ApiResult<OrderDetailDto>> ReplaceItemsAsync(int id, ReplaceOrderItemsRequest request, CancellationToken cancellationToken = default) =>
        _api.PutAsync<OrderDetailDto>($"api/orders/{id}/items", request, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> SubmitAsync(int id, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/submit", null, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<OrderDetailDto>> WithdrawBillAsync(int id, WithdrawBillRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/withdraw-bill", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<OrderDetailDto>> CreateSupplementalAsync(int id, AppendOrderItemsRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/supplemental", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<OrderDetailDto>> AppendItemsAsync(int id, AppendOrderItemsRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/items", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<OrderDetailDto>> CancelAsync(int id, CancelOrderRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/cancel", request, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> TransferAsync(int id, TransferOrderRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/transfer", request, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> ServeAsync(int id, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/serve", null, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> ServeAsync(int id, IReadOnlyList<int> ticketIds, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/serve", new ServeOrderRequest { TicketIds = ticketIds }, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> AmendItemAsync(int id, int itemId, AmendItemRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/items/{itemId}/amend", request, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> MarkDepartedAsync(int id, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/departed", null, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> ChangeChairsAsync(int id, HotelPOS.Contracts.Floor.ChangeOrderChairsRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/chairs/change", request, cancellationToken);

    public Task<ApiResult<ConsolidationPreviewDto>> GetConsolidationPreviewAsync(int targetOrderId, IReadOnlyList<int> sourceOrderIds, CancellationToken cancellationToken = default) =>
        _api.GetAsync<ConsolidationPreviewDto>($"api/orders/consolidation-preview?targetOrderId={targetOrderId}&{string.Join("&", sourceOrderIds.Select(id => $"sourceOrderIds={id}"))}", cancellationToken);

    public Task<ApiResult<OrderDetailDto>> ConsolidateAsync(ConsolidateOrdersRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>("api/orders/consolidate", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<KitchenTicketDto>> ConfirmTicketPickupAsync(int ticketId, CancellationToken cancellationToken = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/pickup", null, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> CancelItemAsync(int id, int itemId, CancelOrderItemRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/items/{itemId}/cancel", request, cancellationToken);

    public Task<ApiResult<BillDetailDto>> RequestBillAsync(int id, Guid idempotencyKey, CancellationToken cancellationToken = default, bool splitBySeat = false) =>
        _api.PostAsync<BillDetailDto>($"api/orders/{id}/request-bill" + (splitBySeat ? "?splitBySeat=true" : string.Empty), null, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<BillDetailDto>> GetBillAsync(int billId, CancellationToken cancellationToken = default) =>
        _api.GetAsync<BillDetailDto>($"api/billing/{billId}", cancellationToken);
}
