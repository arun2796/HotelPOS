using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Menu;

namespace HotelPOS.Client.Services;

/// <summary>The existing kitchen endpoints (same routes and policies as the desktop Kitchen Display) plus the station choice kept on this device.</summary>
public sealed class KitchenApi
{
    public const string StationKey = "hotelpos.kitchen.station";
    public const string ShowPicturesKey = "hotelpos.kitchen.show-pictures";

    private readonly WebApiClient _api;
    private readonly IBrowserStorage _storage;

    public KitchenApi(WebApiClient api, IBrowserStorage storage)
    {
        _api = api;
        _storage = storage;
    }

    public Task<ApiResult<KitchenTicketListDto>> ListAsync(int? stationId, CancellationToken ct = default) =>
        _api.GetAsync<KitchenTicketListDto>(stationId is { } id ? $"api/kitchen/orders?stationId={id}" : "api/kitchen/orders", ct);

    /// <summary>The order behind a ticket (guest count, order notes). Any signed-in role may read it; the kitchen never shows its prices.</summary>
    public Task<ApiResult<HotelPOS.Contracts.Orders.OrderDetailDto>> GetOrderAsync(int orderId, CancellationToken ct = default) =>
        _api.GetAsync<HotelPOS.Contracts.Orders.OrderDetailDto>($"api/orders/{orderId}", ct);

    public Task<ApiResult<KitchenTicketListDto>> CompletedAsync(CancellationToken ct = default) =>
        _api.GetAsync<KitchenTicketListDto>("api/kitchen/orders/completed", ct);

    public Task<ApiResult<KitchenTicketDto>> ActAsync(int ticketId, string action, CancellationToken ct = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/{action}", null, null, ct);

    /// <summary>KIT-005: a Ready ticket goes back to the stove; the reason is required and the waiter is told.</summary>
    public Task<ApiResult<KitchenTicketDto>> RecallAsync(int ticketId, string reason, CancellationToken ct = default) => RecallAsync(ticketId, reason, null, ct);

    /// <summary>The same recall carrying a manager's single-use approval token (setting Kitchen.RecallNeedsApproval, KIT-005).</summary>
    public Task<ApiResult<KitchenTicketDto>> RecallAsync(int ticketId, string reason, HotelPOS.Contracts.Billing.ManagerApprovalDto? approval, CancellationToken ct = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/recall", new RecallRequest { Reason = reason.Trim(), Approval = approval }, null, ct);

    /// <summary>POST api/auth/approval: a manager's username and password become a short-lived single-use token for one kitchen action.</summary>
    public Task<ApiResult<HotelPOS.Contracts.Auth.ApprovalTokenResponse>> RequestApprovalTokenAsync(HotelPOS.Contracts.Auth.ApprovalTokenRequest request, CancellationToken ct = default) =>
        _api.PostAsync<HotelPOS.Contracts.Auth.ApprovalTokenResponse>("api/auth/approval", request, null, ct);

    /// <summary>KIT-004 / BD-05: takeaway or delivery food handed over at the counter (permission kitchen.handover).</summary>
    public Task<ApiResult<KitchenTicketDto>> HandoverAsync(int ticketId, string? collectedBy, CancellationToken ct = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/handover", new HandoverRequest { CollectedBy = string.IsNullOrWhiteSpace(collectedBy) ? null : collectedBy.Trim() }, null, ct);

    /// <summary>
    /// The CANCEL / AMEND slips of one ticket, oldest first (KIT-006). Server dependency: this read route is not in the API yet
    /// (the slips are only reachable through the print documents), so a failure is treated as "no history to show".
    /// </summary>
    public Task<ApiResult<List<KitchenAmendmentDto>>> GetAmendmentsAsync(int ticketId, CancellationToken ct = default) =>
        _api.GetAsync<List<KitchenAmendmentDto>>($"api/kitchen/orders/{ticketId}/amendments", ct);

    public Task<ApiResult<List<StationDto>>> GetStationsAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<StationDto>>("api/stations", ct);

    public Task<ApiResult<List<SettingDto>>> GetPublicSettingsAsync(CancellationToken ct = default) =>
        _api.GetAsync<List<SettingDto>>("api/settings", ct);

    /// <summary>The compact menu (names, availability and stock counts); the stock page reads it fresh, not through the waiter's cache.</summary>
    public Task<ApiResult<MenuDto>> GetMenuAsync(CancellationToken ct = default) =>
        _api.GetAsync<MenuDto>("api/menu", ct);

    /// <summary>
    /// PATCH api/menu-items/{id}/stock (permission menu.availability, which the Kitchen role has): sets, adds to or stops the stock count.
    /// An item that reaches 0 becomes unavailable on the server by itself.
    /// </summary>
    public Task<ApiResult<MenuItemDto>> SetStockAsync(int menuItemId, SetStockRequest request, CancellationToken ct = default) =>
        _api.SendAsync<MenuItemDto>(HttpMethod.Patch, $"api/menu-items/{menuItemId}/stock", request, null, ct);

    /// <summary>PATCH api/menu-items/{id}/availability (permission menu.availability): the sold-out switch, independent of the count (STK-004). A dish that has run out by count cannot be switched back on until it is refilled.</summary>
    public Task<ApiResult<MenuItemDto>> SetAvailabilityAsync(int menuItemId, bool isAvailable, CancellationToken ct = default) =>
        _api.SendAsync<MenuItemDto>(HttpMethod.Patch, $"api/menu-items/{menuItemId}/availability", new SetAvailabilityRequest { IsAvailable = isAvailable }, null, ct);

    public async ValueTask<int?> GetStationPreferenceAsync() =>
        int.TryParse(await _storage.GetAsync(StationKey), out var id) ? id : null;

    /// <summary>Phase 22 P5: "Show item pictures on tickets" for this device. Off until someone turns it on (E10); the detail pane always shows them.</summary>
    public async ValueTask<bool> GetShowPicturesAsync() => await _storage.GetAsync(ShowPicturesKey) == "1";

    public ValueTask SetShowPicturesAsync(bool show) => show ? _storage.SetAsync(ShowPicturesKey, "1") : _storage.RemoveAsync(ShowPicturesKey);

    public ValueTask SetStationPreferenceAsync(int? stationId) =>
        stationId is { } id ? _storage.SetAsync(StationKey, id.ToString(System.Globalization.CultureInfo.InvariantCulture)) : _storage.RemoveAsync(StationKey);
}
