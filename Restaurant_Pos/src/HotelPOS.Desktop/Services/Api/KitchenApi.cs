using System.Globalization;
using HotelPOS.Contracts.Kitchen;

namespace HotelPOS.Desktop.Services.Api;

public interface IKitchenApi
{
    Task<ApiResult<KitchenTicketListDto>> GetOpenAsync(int? stationId, CancellationToken cancellationToken = default);

    Task<ApiResult<KitchenTicketListDto>> GetCompletedAsync(DateOnly? businessDay, CancellationToken cancellationToken = default);

    Task<ApiResult<KitchenTicketDto>> GetAsync(int ticketId, CancellationToken cancellationToken = default);

    Task<ApiResult<KitchenTicketDto>> ActAsync(int ticketId, string action, CancellationToken cancellationToken = default);

    // KIT-005: a Ready ticket goes back to the stove; the reason is required and the waiter is told.
    Task<ApiResult<KitchenTicketDto>> RecallAsync(int ticketId, string reason, CancellationToken cancellationToken = default);

    // KIT-004 / BD-05: takeaway or delivery food handed over at the counter (permission kitchen.handover).
    Task<ApiResult<KitchenTicketDto>> HandoverAsync(int ticketId, string? collectedBy, CancellationToken cancellationToken = default);

    // KIT-006 / ORD-007: the CANCEL / AMEND slips of one ticket, oldest first (GET api/kitchen/orders/{id}/amendments - the server contract is KitchenAmendmentDto;
    // an older server answers 404 and the screen then shows only the count).
    Task<ApiResult<List<KitchenAmendmentDto>>> GetAmendmentsAsync(int ticketId, CancellationToken cancellationToken = default);
}

public static class KitchenActions
{
    public const string Accept = "accept";
    public const string Start = "start";
    public const string Ready = "ready";
    public const string Complete = "complete";
    public const string Recall = "recall";
    public const string Handover = "handover";

    // The kitchen screen's one-tap "Served" (kitchen.operate): clears a Ready ticket, dine-in or takeaway.
    public const string Serve = "serve";
}

public sealed class KitchenApi : IKitchenApi
{
    private readonly IApiClient _api;

    public KitchenApi(IApiClient api)
    {
        _api = api;
    }

    public Task<ApiResult<KitchenTicketListDto>> GetOpenAsync(int? stationId, CancellationToken cancellationToken = default) =>
        _api.GetAsync<KitchenTicketListDto>(stationId is { } id ? $"api/kitchen/orders?stationId={id}" : "api/kitchen/orders", cancellationToken);

    public Task<ApiResult<KitchenTicketListDto>> GetCompletedAsync(DateOnly? businessDay, CancellationToken cancellationToken = default) =>
        _api.GetAsync<KitchenTicketListDto>(businessDay is { } day
            ? $"api/kitchen/orders/completed?date={day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
            : "api/kitchen/orders/completed", cancellationToken);

    public Task<ApiResult<KitchenTicketDto>> GetAsync(int ticketId, CancellationToken cancellationToken = default) =>
        _api.GetAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}", cancellationToken);

    public Task<ApiResult<KitchenTicketDto>> ActAsync(int ticketId, string action, CancellationToken cancellationToken = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/{action}", null, cancellationToken);

    public Task<ApiResult<KitchenTicketDto>> RecallAsync(int ticketId, string reason, CancellationToken cancellationToken = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/recall", new RecallRequest { Reason = reason.Trim() }, cancellationToken);

    public Task<ApiResult<KitchenTicketDto>> HandoverAsync(int ticketId, string? collectedBy, CancellationToken cancellationToken = default) =>
        _api.PostAsync<KitchenTicketDto>($"api/kitchen/orders/{ticketId}/handover",
            new HandoverRequest { CollectedBy = string.IsNullOrWhiteSpace(collectedBy) ? null : collectedBy.Trim() }, cancellationToken);

    public Task<ApiResult<List<KitchenAmendmentDto>>> GetAmendmentsAsync(int ticketId, CancellationToken cancellationToken = default) =>
        _api.GetAsync<List<KitchenAmendmentDto>>($"api/kitchen/orders/{ticketId}/amendments", cancellationToken);
}
