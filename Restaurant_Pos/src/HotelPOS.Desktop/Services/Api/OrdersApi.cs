using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Desktop.Services.Api;

public interface IOrdersApi
{
    Task<ApiResult<OrderDetailDto>> CreateAsync(CreateOrderRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> GetAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>The order a send with this Idempotency-Key created or appended to (not found when the server never saw it): "did my send arrive?" (RT-001).</summary>
    Task<ApiResult<OrderDetailDto>> GetByKeyAsync(Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<List<OrderSummaryDto>>> GetActiveAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ReplaceItemsAsync(int id, ReplaceOrderItemsRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> SubmitAsync(int id, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> AppendItemsAsync(int id, AppendOrderItemsRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> CancelAsync(int id, CancelOrderRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> TransferAsync(int id, TransferOrderRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ServeAsync(int id, CancellationToken cancellationToken = default);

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

    public Task<ApiResult<OrderDetailDto>> GetAsync(int id, CancellationToken cancellationToken = default) =>
        _api.GetAsync<OrderDetailDto>($"api/orders/{id}", cancellationToken);

    public Task<ApiResult<OrderDetailDto>> GetByKeyAsync(Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.GetAsync<OrderDetailDto>($"api/orders/by-key/{idempotencyKey}", cancellationToken);

    public Task<ApiResult<List<OrderSummaryDto>>> GetActiveAsync(CancellationToken cancellationToken = default) =>
        _api.GetAsync<List<OrderSummaryDto>>("api/orders/active", cancellationToken);

    public Task<ApiResult<OrderDetailDto>> ReplaceItemsAsync(int id, ReplaceOrderItemsRequest request, CancellationToken cancellationToken = default) =>
        _api.PutAsync<OrderDetailDto>($"api/orders/{id}/items", request, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> SubmitAsync(int id, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/submit", null, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> AppendItemsAsync(int id, AppendOrderItemsRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/items", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<OrderDetailDto>> CancelAsync(int id, CancelOrderRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/cancel", request, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> TransferAsync(int id, TransferOrderRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/transfer", request, cancellationToken);

    public Task<ApiResult<OrderDetailDto>> ServeAsync(int id, CancellationToken cancellationToken = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{id}/serve", null, cancellationToken);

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
