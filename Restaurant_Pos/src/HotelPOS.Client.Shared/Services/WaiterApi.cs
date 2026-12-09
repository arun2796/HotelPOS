using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Client.Services;

/// <summary>The existing endpoints the waiter screens use (same routes, policies and DTOs as the desktop OrdersApi/TablesApi).</summary>
public sealed class WaiterApi
{
    private readonly WebApiClient _api;
    private MenuDto? _menu;
    private MenuDto? _stale;
    private readonly IMenuCacheStore _diskCache;
    private readonly string _serverKey;
    private bool _diskTried;

    public WaiterApi(WebApiClient api, IMenuCacheStore? diskCache = null, IClientHost? host = null)
    {
        _api = api;
        _diskCache = diskCache ?? new NoMenuCacheStore();
        _serverKey = host?.ServerBase.ToString() ?? string.Empty;
    }

    /// <summary>Shown when the server answers 409 CONCURRENCY_CONFLICT (<see cref="ApiResult{T}.IsConflict"/>).</summary>
    public const string ConflictMessage = "Changed on another device — reloaded";

    public MenuDto? CachedMenu => _menu;

    public Task<ApiResult<TableMapDto>> GetTableMapAsync(CancellationToken ct = default) =>
        _api.GetAsync<TableMapDto>("api/tables", ct);

    public Task<ApiResult<WaiterTablesOverviewDto>> GetMyTablesAsync(CancellationToken ct = default) =>
        _api.GetAsync<WaiterTablesOverviewDto>("api/tables/my", ct);

    public Task<ApiResult<TableDetailDto>> GetTableAsync(int tableId, CancellationToken ct = default) =>
        _api.GetAsync<TableDetailDto>($"api/tables/{tableId}", ct);

    public Task<ApiResult<OrderDetailDto>> TransferOrderAsync(int orderId, TransferOrderRequest request, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/transfer", request, null, ct);

    public Task<ApiResult<TableDto>> OccupyAsync(int tableId, int guests, string rowVersion, CancellationToken ct = default) =>
        _api.PostAsync<TableDto>($"api/tables/{tableId}/occupy", new OccupyTableRequest { GuestCount = guests, RowVersion = rowVersion }, null, ct);

    public Task<ApiResult<TableDto>> ReleaseAsync(int tableId, CancellationToken ct = default) =>
        _api.PostAsync<TableDto>($"api/tables/{tableId}/release", null, null, ct);

    /// <summary>Merges a free companion table into the table the party sits at; the companion is locked and its guests are billed on the primary table's order.</summary>
    public Task<ApiResult<TableDto>> MergeAsync(int primaryTableId, int companionTableId, CancellationToken ct = default) =>
        _api.PostAsync<TableDto>($"api/tables/{primaryTableId}/merge", new MergeTablesRequest { CompanionTableId = companionTableId }, null, ct);

    /// <summary>Frees a merged companion table (the id is the companion's, not the primary's).</summary>
    public Task<ApiResult<TableDto>> UnmergeAsync(int companionTableId, CancellationToken ct = default) =>
        _api.PostAsync<TableDto>($"api/tables/{companionTableId}/unmerge", null, null, ct);

    /// <summary>The compact menu, cached until <see cref="InvalidateMenu"/> (MenuChanged event) or a newer version arrives.</summary>
    public async Task<ApiResult<MenuDto>> GetMenuAsync(CancellationToken ct = default)
    {
        if (_menu is not null)
        {
            return ApiResult<MenuDto>.Ok(_menu, System.Net.HttpStatusCode.OK);
        }

        // PF5: an invalidated menu is asked for with the version still held; "not modified" (the usual answer when the event was
        // only a stock patch that could not be applied, or a duplicate) costs a few bytes instead of the whole menu.
        // After a restart nothing is in memory: the copy kept on the device supplies the version to revalidate with.
        if (!_diskTried && _stale is null)
        {
            _diskTried = true;
            _stale = await _diskCache.LoadAsync(_serverKey);
        }

        var stale = _stale;
        var result = await _api.GetAsync<MenuDto>(stale is null ? "api/menu" : $"api/menu?version={stale.Version}", ct);
        if (result.Success && result.Data is { } menu)
        {
            if (menu.NotModified && stale is not null)
            {
                _menu = stale;
                return ApiResult<MenuDto>.Ok(stale, result.StatusCode ?? System.Net.HttpStatusCode.OK);
            }

            if (!menu.NotModified)
            {
                _menu = menu;
                _ = _diskCache.SaveAsync(_serverKey, menu);
            }
        }

        return result;
    }

    public void InvalidateMenu()
    {
        _stale = _menu ?? _stale;
        _menu = null;
    }

    /// <summary>The menu version held in the cache (null when nothing is cached).</summary>
    public int? CachedMenuVersion => _menu?.Version;

    /// <summary>Live stock: patches the cached menu in place from a StockChanged event. False when the cache is not exactly one version behind (reload it).</summary>
    public bool ApplyStock(StockChangedEvent change)
    {
        var next = MenuStockPatch.Apply(_menu, change.MenuVersion, change.Levels);
        if (next is null)
        {
            return false;
        }

        _menu = next;
        return true;
    }

    public Task<ApiResult<OrderDetailDto>> GetOrderAsync(int orderId, CancellationToken ct = default) =>
        _api.GetAsync<OrderDetailDto>($"api/orders/{orderId}", ct);

    // Did a send whose reply was lost succeed? The order created, or appended to, with that Idempotency-Key.
    public Task<ApiResult<OrderDetailDto>> GetOrderByKeyAsync(Guid key, CancellationToken ct = default) =>
        _api.GetAsync<OrderDetailDto>($"api/orders/by-key/{key}", ct);

    /// <summary>Phase 7 (WT2): the waiter home in one call (my groups, tickets, bills, held orders, free tables).</summary>
    public Task<ApiResult<WaiterHomeDto>> GetHomeAsync(CancellationToken ct = default) =>
        _api.GetAsync<WaiterHomeDto>("api/waiter/home", ct);

    /// <summary>Phase 7 (WT3): the 12 dishes ordered most in the last 7 days.</summary>
    public Task<ApiResult<List<FrequentItemDto>>> GetFrequentItemsAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<FrequentItemDto>>("api/waiter/frequent-items", ct);

    public Task<ApiResult<List<OrderSummaryDto>>> GetActiveOrdersAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<OrderSummaryDto>>("api/orders/active", ct);

    public Task<ApiResult<OrderDetailDto>> CreateOrderAsync(CreateOrderRequest request, Guid key, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>("api/orders", request, key, ct);

    public Task<ApiResult<OrderDetailDto>> CreateTableOrderAsync(int tableId, CreateTableOrderRequest request, Guid key, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/tables/{tableId}/orders", request, key, ct);

    public Task<ApiResult<OrderDetailDto>> AssignOrderChairsAsync(int orderId, AssignOrderChairsRequest request, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/chairs", request, null, ct);

    // Phase 4: the group has paid and its guests got up (frees only its own chairs); one guest of a group leaves early; a wiped chair becomes free.
    public Task<ApiResult<OrderDetailDto>> MarkDepartedAsync(int orderId, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/departed", null, null, ct);

    /// <summary>UAT-03: Edit details of a delivery that already exists (adding items never sends the customer again).</summary>
    public Task<ApiResult<OrderDetailDto>> UpdateDeliveryDetailsAsync(int orderId, UpdateDeliveryDetailsRequest request, CancellationToken ct = default) =>
        _api.PutAsync<OrderDetailDto>($"api/orders/{orderId}/delivery-details", request, null, ct);

    public Task<ApiResult<OrderDetailDto>> ChangeOrderChairsAsync(int orderId, ChangeOrderChairsRequest request, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/chairs/change", request, null, ct);

    public Task<ApiResult<TableDto>> MarkChairsCleanAsync(int tableId, MarkChairsCleanRequest request, CancellationToken ct = default) =>
        _api.PostAsync<TableDto>($"api/tables/{tableId}/chairs/clean", request, null, ct);

    // Phase 5 (MT7): what combining orders would do, then do it. The versions come from the preview the waiter just read.
    public Task<ApiResult<ConsolidationPreviewDto>> GetConsolidationPreviewAsync(int targetOrderId, IEnumerable<int> sourceOrderIds, CancellationToken ct = default) =>
        _api.GetAsync<ConsolidationPreviewDto>($"api/orders/consolidation-preview?targetOrderId={targetOrderId}&{string.Join("&", sourceOrderIds.Select(id => $"sourceOrderIds={id}"))}", ct);

    public Task<ApiResult<OrderDetailDto>> ConsolidateOrdersAsync(ConsolidateOrdersRequest request, Guid key, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>("api/orders/consolidate", request, key, ct);

    public Task<ApiResult<OrderDetailDto>> AppendItemsAsync(int orderId, AppendOrderItemsRequest request, Guid key, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/items", request, key, ct);

    public Task<ApiResult<OrderDetailDto>> ServeAsync(int orderId, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/serve", null, null, ct);

    public Task<ApiResult<OrderDetailDto>> CancelOrderAsync(int orderId, string? reason, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/cancel", new CancelOrderRequest { Reason = reason }, null, ct);

    public Task<ApiResult<BillDetailDto>> RequestBillAsync(int orderId, Guid key, CancellationToken ct = default) =>
        _api.PostAsync<BillDetailDto>($"api/orders/{orderId}/request-bill", null, key, ct);

    // Phase 12 (SEC-008): what this user may do with the order / bill now; the pages render their buttons from it.
    public Task<ApiResult<CapabilitiesDto>> GetOrderCapabilitiesAsync(int orderId, CancellationToken ct = default) =>
        _api.GetAsync<CapabilitiesDto>($"api/orders/{orderId}/capabilities", ct);

    public Task<ApiResult<CapabilitiesDto>> GetBillCapabilitiesAsync(int billId, CancellationToken ct = default) =>
        _api.GetAsync<CapabilitiesDto>($"api/bills/{billId}/capabilities", ct);

    public Task<ApiResult<BillDetailDto>> GetBillAsync(int billId, CancellationToken ct = default) =>
        _api.GetAsync<BillDetailDto>($"api/billing/{billId}", ct);

    public Task<ApiResult<byte[]>> GetBillPdfAsync(int billId, CancellationToken ct = default) =>
        _api.GetBytesAsync($"api/print/invoice/{billId}.pdf?paper=80", ct);

    // ---- Phase 21.1 (W5/W6): existing endpoints the phone did not call before. Same routes and policies as the desktop OrdersApi.

    /// <summary>The signed-in waiter's orders of one day (any status), newest first: the "Completed" tab. Single page, up to 200.</summary>
    public Task<ApiResult<PagedResult<OrderSummaryDto>>> GetOrdersAsync(int waiterId, DateTime fromUtc, CancellationToken ct = default) =>
        _api.GetAsync<PagedResult<OrderSummaryDto>>($"api/orders?waiterId={waiterId}&fromUtc={Uri.EscapeDataString(fromUtc.ToString("O"))}&pageSize={PagedQuery.MaxPageSize}", ct);

    /// <summary>Client UAT 2026-12-09: the signed-in user's finished orders since <paramref name="fromUtc"/> (closed, cancelled, or paid with nothing left in the kitchen), newest closed first: the "Completed" tab. The same History scope as the desktop.</summary>
    public Task<ApiResult<PagedResult<OrderSummaryDto>>> GetOrderHistoryAsync(DateTime fromUtc, CancellationToken ct = default) =>
        _api.GetAsync<PagedResult<OrderSummaryDto>>(OrderQueryString.For(new OrderQuery { Scope = OrderListScope.History, Mine = true, FromUtc = fromUtc, PageSize = PagedQuery.MaxPageSize }), ct);

    /// <summary>The signed-in waiter's held/draft orders: the "Held" tab.</summary>
    public Task<ApiResult<PagedResult<OrderSummaryDto>>> GetHeldOrdersAsync(CancellationToken ct = default) =>
        _api.GetAsync<PagedResult<OrderSummaryDto>>($"api/orders?status=Draft&mine=true&pageSize={PagedQuery.MaxPageSize}", ct);

    /// <summary>Replaces the items of a held (draft) order; the row version makes a concurrent edit a conflict. The server refuses it once the order is sent.</summary>
    public Task<ApiResult<OrderDetailDto>> ReplaceItemsAsync(int orderId, ReplaceOrderItemsRequest request, CancellationToken ct = default) =>
        _api.PutAsync<OrderDetailDto>($"api/orders/{orderId}/items", request, null, ct);

    /// <summary>Submits a draft order to the kitchen. With a key, a retry after a lost answer is replayed by the server (ORD-009).</summary>
    public Task<ApiResult<OrderDetailDto>> SubmitOrderAsync(int orderId, Guid? key = null, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/submit", null, key, ct);

    /// <summary>Takes a bill request back so items can be added again (AO3). RowVersion is the order's version as the screen saw it.</summary>
    public Task<ApiResult<OrderDetailDto>> WithdrawBillAsync(int orderId, WithdrawBillRequest request, Guid? key = null, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/withdraw-bill", request, key, ct);

    /// <summary>New items for a paid (or part paid) order: a supplemental order, billed on its own ("Bill A+"). The server requires the key.</summary>
    public Task<ApiResult<OrderDetailDto>> CreateSupplementalOrderAsync(int orderId, AppendOrderItemsRequest request, Guid key, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/supplemental", request, key, ct);

    /// <summary>KIT-003: pick up only the listed ready tickets of the order (waiter who owns it, or Manager).</summary>
    public Task<ApiResult<OrderDetailDto>> ServeAsync(int orderId, IReadOnlyList<int> ticketIds, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/serve", new ServeOrderRequest { TicketIds = ticketIds }, null, ct);

    /// <summary>ORD-006 / ORD-007: cancel, reduce, re-note or drop options on a line already with the kitchen; the station prints a CANCEL / AMEND slip.</summary>
    public Task<ApiResult<OrderDetailDto>> AmendItemAsync(int orderId, int itemId, AmendItemRequest request, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/items/{itemId}/amend", request, null, ct);

    /// <summary>
    /// The amend call with the Restock / Waste choice for food taken off before the kitchen started it (STK-001/002). The server's
    /// AmendItemRequest has no such field yet (dependency on the server wave), so it travels as an extra JSON property that an
    /// older server ignores; with no choice the plain request is sent unchanged.
    /// </summary>
    public Task<ApiResult<OrderDetailDto>> AmendItemAsync(int orderId, int itemId, AmendItemRequest request, HotelPOS.Contracts.Enums.StockDisposition? disposition, CancellationToken ct = default) =>
        disposition is null
            ? AmendItemAsync(orderId, itemId, request, ct)
            : _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/items/{itemId}/amend", new AmendWithDisposition(request.Kind, request.NewQuantity, request.NewNote, request.RemoveModifierIds, request.Reason, request.Approval, disposition), null, ct);

    private sealed record AmendWithDisposition(
        HotelPOS.Contracts.Enums.AmendKind Kind,
        int? NewQuantity,
        string? NewNote,
        IReadOnlyList<int>? RemoveModifierIds,
        string? Reason,
        HotelPOS.Contracts.Billing.ManagerApprovalDto? Approval,
        HotelPOS.Contracts.Enums.StockDisposition? Disposition);

    /// <summary>Phase 15: cancel with a manager approval token and/or an explicit Restock / Waste choice (STK-001/002).</summary>
    public Task<ApiResult<OrderDetailDto>> CancelOrderAsync(int orderId, CancelOrderRequest request, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/cancel", request, null, ct);

    public Task<ApiResult<OrderDetailDto>> CancelItemAsync(int orderId, int itemId, CancelOrderItemRequest request, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/items/{itemId}/cancel", request, null, ct);

    /// <summary>
    /// POST api/auth/approval (any signed-in user): a manager's username and password become a 2-minute single-use token for one
    /// action type. Kitchen-line actions only on Android; the password is never part of the business request.
    /// </summary>
    public Task<ApiResult<HotelPOS.Contracts.Auth.ApprovalTokenResponse>> RequestApprovalTokenAsync(HotelPOS.Contracts.Auth.ApprovalTokenRequest request, CancellationToken ct = default) =>
        _api.PostAsync<HotelPOS.Contracts.Auth.ApprovalTokenResponse>("api/auth/approval", request, null, ct);

    public Task<ApiResult<OrderDetailDto>> CancelItemAsync(int orderId, int itemId, string? reason, CancellationToken ct = default) =>
        _api.PostAsync<OrderDetailDto>($"api/orders/{orderId}/items/{itemId}/cancel", new CancelOrderItemRequest { Reason = reason }, null, ct);

    /// <summary>One kitchen ticket with its stage times (accepted, started, ready, served); waiters may read it (controller role list).</summary>
    public Task<ApiResult<KitchenTicketDto>> GetTicketAsync(int ticketId, CancellationToken ct = default) =>
        _api.GetAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}", ct);

    public Task<ApiResult<KitchenTicketDto>> ConfirmTicketPickupAsync(int ticketId, CancellationToken ct = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/pickup", null, cancellationToken: ct);

    public Task<ApiResult<PagedResult<HotelPOS.Contracts.Reservations.ReservationDto>>> GetReservationsAsync(HotelPOS.Contracts.Reservations.ReservationQuery query, CancellationToken ct = default)
    {
        var url = new System.Text.StringBuilder("api/reservations?page=").Append(query.Page.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append("&pageSize=").Append(query.PageSize.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (query.TableId is { } tableId)
            url.Append("&tableId=").Append(tableId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (query.Status is { } status)
            url.Append("&status=").Append(((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (query.FromUtc is { } fromUtc)
            url.Append("&fromUtc=").Append(Uri.EscapeDataString(fromUtc.ToString("O")));
        if (query.ToUtc is { } toUtc)
            url.Append("&toUtc=").Append(Uri.EscapeDataString(toUtc.ToString("O")));
        if (!string.IsNullOrWhiteSpace(query.Search))
            url.Append("&search=").Append(Uri.EscapeDataString(query.Search.Trim()));

        return _api.GetAsync<PagedResult<HotelPOS.Contracts.Reservations.ReservationDto>>(url.ToString(), ct);
    }

    public Task<ApiResult<HotelPOS.Contracts.Reservations.ReservationDto>> SeatReservationAsync(int reservationId, HotelPOS.Contracts.Reservations.SeatReservationRequest request, CancellationToken ct = default) =>
        _api.PostAsync<HotelPOS.Contracts.Reservations.ReservationDto>($"api/reservations/{reservationId}/seat", request, null, ct);

    public Task<ApiResult<HotelPOS.Contracts.Reservations.ReservationDto>> CancelReservationAsync(int reservationId, HotelPOS.Contracts.Reservations.CancelReservationRequest request, CancellationToken ct = default) =>
        _api.PostAsync<HotelPOS.Contracts.Reservations.ReservationDto>($"api/reservations/{reservationId}/cancel", request, null, ct);

    /// <summary>BD-32: seats the longest-waiting party that fits the table's free chairs (reservations.manage).</summary>
    public Task<ApiResult<HotelPOS.Contracts.Floor.WaitlistEntryDto>> PromoteWaitlistAsync(int tableId, CancellationToken ct = default) =>
        _api.PostAsync<HotelPOS.Contracts.Floor.WaitlistEntryDto>($"api/reservations/waitlist/promote/{tableId}", null, null, ct);
}
