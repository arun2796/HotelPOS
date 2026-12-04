using System.Globalization;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;

namespace HotelPOS.Desktop.Services.Api;

public interface IBillingApi
{
    Task<ApiResult<List<BillSummaryDto>>> GetPendingAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<List<BillSummaryDto>>> GetClosedAsync(DateOnly? businessDay, string? search, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> GetAsync(int id, CancellationToken cancellationToken = default);

    Task<ApiResult<ApprovalTokenResponse>> RequestApprovalTokenAsync(ApprovalTokenRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> ClaimAsync(int id, bool takeOver = false, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> ReleaseAsync(int id, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> SetDiscountAsync(int id, ApplyDiscountRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> ClearDiscountAsync(int id, string rowVersion, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> SetCustomerAsync(int id, UpdateCustomerRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> FinalizeAsync(int id, string rowVersion, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> AddPaymentAsync(int id, AddPaymentRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> ReopenAsync(int id, ReopenBillRequest request, CancellationToken cancellationToken = default);

    // Separate bills for the guests of one table (by seat); only on an open bill.
    Task<ApiResult<BillDetailDto>> SplitAsync(int id, SplitBillRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> VoidAsync(int id, VoidBillRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<BillDetailDto>> RefundAsync(int id, RefundRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>Phase 10 (BIL-002): undo a payment taken by mistake on an unsettled invoice.</summary>
    Task<ApiResult<BillDetailDto>> ReversePaymentAsync(int id, ReversePaymentRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>Phase 10 (BIL-005): a discount on one line (value 0 removes it).</summary>
    Task<ApiResult<BillDetailDto>> SetItemDiscountAsync(int id, SetItemDiscountRequest request, CancellationToken cancellationToken = default);

    /// <summary>Phase 12 (SEC-003): what the signed-in user may do with this bill right now; the buttons follow it.</summary>
    Task<ApiResult<HotelPOS.Contracts.Security.CapabilitiesDto>> GetCapabilitiesAsync(int id, CancellationToken cancellationToken = default);

    // PAY-004: how the receipt of a payment ended (Printed or Failed).
    Task<ApiResult<BillDetailDto>> RecordReceiptPrintAsync(int paymentId, ReceiptPrintStatus status, CancellationToken cancellationToken = default);

    // BIL-012: one bill for several orders that have an unpaid bill; the first id is the target.
    Task<ApiResult<BillDetailDto>> CombineAsync(IReadOnlyList<int> billIds, CancellationToken cancellationToken = default);

    Task<ApiResult<List<DiscountDto>>> GetDiscountsAsync(bool includeInactive, CancellationToken cancellationToken = default);

    Task<ApiResult<DiscountDto>> SaveDiscountAsync(int? id, SaveDiscountRequest request, CancellationToken cancellationToken = default);

    Task<ApiResult<List<PaymentMethodDto>>> GetPaymentMethodsAsync(bool includeInactive, CancellationToken cancellationToken = default);

    Task<ApiResult<PaymentMethodDto>> SavePaymentMethodAsync(int? id, SavePaymentMethodRequest request, CancellationToken cancellationToken = default);
}

public sealed class BillingApi : IBillingApi
{
    private readonly IApiClient _api;

    public BillingApi(IApiClient api)
    {
        _api = api;
    }

    public Task<ApiResult<ApprovalTokenResponse>> RequestApprovalTokenAsync(ApprovalTokenRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<ApprovalTokenResponse>("api/auth/approval", request, cancellationToken);

    public Task<ApiResult<List<BillSummaryDto>>> GetPendingAsync(CancellationToken cancellationToken = default) =>
        _api.GetAsync<List<BillSummaryDto>>("api/billing/pending", cancellationToken);

    public Task<ApiResult<List<BillSummaryDto>>> GetClosedAsync(DateOnly? businessDay, string? search, CancellationToken cancellationToken = default)
    {
        var query = new List<string>();
        if (businessDay is { } day)
        {
            query.Add("date=" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            query.Add("search=" + Uri.EscapeDataString(search.Trim()));
        }

        return _api.GetAsync<List<BillSummaryDto>>(query.Count == 0 ? "api/billing/closed" : "api/billing/closed?" + string.Join("&", query), cancellationToken);
    }

    public Task<ApiResult<BillDetailDto>> GetAsync(int id, CancellationToken cancellationToken = default) =>
        _api.GetAsync<BillDetailDto>($"api/billing/{id}", cancellationToken);

    public Task<ApiResult<BillDetailDto>> ClaimAsync(int id, bool takeOver = false, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/claim", new ClaimBillRequest { Override = takeOver }, cancellationToken);

    public Task<ApiResult<BillDetailDto>> ReleaseAsync(int id, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/release", null, cancellationToken);

    public Task<ApiResult<BillDetailDto>> SetDiscountAsync(int id, ApplyDiscountRequest request, CancellationToken cancellationToken = default) =>
        _api.PutAsync<BillDetailDto>($"api/billing/{id}/discount", request, cancellationToken);

    public Task<ApiResult<BillDetailDto>> ClearDiscountAsync(int id, string rowVersion, CancellationToken cancellationToken = default) =>
        _api.DeleteAsync<BillDetailDto>($"api/billing/{id}/discount?rowVersion={Uri.EscapeDataString(rowVersion)}", cancellationToken);

    public Task<ApiResult<BillDetailDto>> SetCustomerAsync(int id, UpdateCustomerRequest request, CancellationToken cancellationToken = default) =>
        _api.PutAsync<BillDetailDto>($"api/billing/{id}/customer", request, cancellationToken);

    public Task<ApiResult<BillDetailDto>> FinalizeAsync(int id, string rowVersion, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/finalize", new BillActionRequest { RowVersion = rowVersion }, cancellationToken);

    public Task<ApiResult<BillDetailDto>> AddPaymentAsync(int id, AddPaymentRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/payments", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<BillDetailDto>> SplitAsync(int id, SplitBillRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/split", request, cancellationToken);

    public Task<ApiResult<BillDetailDto>> ReopenAsync(int id, ReopenBillRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/reopen", request, cancellationToken);

    public Task<ApiResult<BillDetailDto>> VoidAsync(int id, VoidBillRequest request, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/void", request, cancellationToken);

    public Task<ApiResult<BillDetailDto>> RefundAsync(int id, RefundRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/refunds", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<BillDetailDto>> ReversePaymentAsync(int id, ReversePaymentRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/{id}/payments/reverse", request, cancellationToken, new ApiRequestOptions { IdempotencyKey = idempotencyKey });

    public Task<ApiResult<BillDetailDto>> SetItemDiscountAsync(int id, SetItemDiscountRequest request, CancellationToken cancellationToken = default) =>
        _api.PutAsync<BillDetailDto>($"api/billing/{id}/items/discount", request, cancellationToken);

    public Task<ApiResult<HotelPOS.Contracts.Security.CapabilitiesDto>> GetCapabilitiesAsync(int id, CancellationToken cancellationToken = default) =>
        _api.GetAsync<HotelPOS.Contracts.Security.CapabilitiesDto>($"api/bills/{id}/capabilities", cancellationToken);

    public Task<ApiResult<BillDetailDto>> RecordReceiptPrintAsync(int paymentId, ReceiptPrintStatus status, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>($"api/billing/payments/{paymentId}/receipt-print", new RecordReceiptPrintRequest { Status = status }, cancellationToken);

    public Task<ApiResult<BillDetailDto>> CombineAsync(IReadOnlyList<int> billIds, CancellationToken cancellationToken = default) =>
        _api.PostAsync<BillDetailDto>("api/billing/combine", new CombineBillsRequest { BillIds = billIds }, cancellationToken);

    public Task<ApiResult<List<DiscountDto>>> GetDiscountsAsync(bool includeInactive, CancellationToken cancellationToken = default) =>
        _api.GetAsync<List<DiscountDto>>($"api/discounts?includeInactive={(includeInactive ? "true" : "false")}", cancellationToken);

    public Task<ApiResult<DiscountDto>> SaveDiscountAsync(int? id, SaveDiscountRequest request, CancellationToken cancellationToken = default) =>
        id is { } existing
            ? _api.PutAsync<DiscountDto>($"api/discounts/{existing}", request, cancellationToken)
            : _api.PostAsync<DiscountDto>("api/discounts", request, cancellationToken);

    public Task<ApiResult<List<PaymentMethodDto>>> GetPaymentMethodsAsync(bool includeInactive, CancellationToken cancellationToken = default) =>
        _api.GetAsync<List<PaymentMethodDto>>($"api/payment-methods?includeInactive={(includeInactive ? "true" : "false")}", cancellationToken);

    public Task<ApiResult<PaymentMethodDto>> SavePaymentMethodAsync(int? id, SavePaymentMethodRequest request, CancellationToken cancellationToken = default) =>
        id is { } existing
            ? _api.PutAsync<PaymentMethodDto>($"api/payment-methods/{existing}", request, cancellationToken)
            : _api.PostAsync<PaymentMethodDto>("api/payment-methods", request, cancellationToken);
}
