using System.Text.Json;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;

namespace HotelPOS.Desktop.Services.Orders;

/// <summary>
/// What the draft list does with a send that may or may not have reached the server (DRF-006): Retry replays the stored request with
/// the same Idempotency-Key and the same body; Check status asks the server what became of the key (GET api/orders/by-key/{key}).
/// Neither ever mints a new key. The Android twin is <c>DraftRecovery</c>.
/// </summary>
public sealed class LocalDraftRecovery
{
    private readonly ILocalDraftStore _drafts;
    private readonly IOrdersApi _api;

    public LocalDraftRecovery(ILocalDraftStore drafts, IOrdersApi api)
    {
        _drafts = drafts;
        _api = api;
    }

    public async Task<DraftRecoveryOutcome> RetryAsync(DraftKey draftKey, CancellationToken cancellationToken = default)
    {
        var draft = _drafts.Load(draftKey);
        if (draft is not { PendingKey: { } key })
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.NeverReceived, "Nothing is waiting for confirmation on this draft.");
        }

        if (draft.PendingRequest is not { } body)
        {
            // A key left over from before requests were stored: the body cannot be replayed, so ask what became of it.
            return await CheckStatusAsync(draftKey, cancellationToken);
        }

        var result = draft.PendingIsAppend && (draft.OrderId ?? draftKey.OrderId) is { } appendOrderId
            ? await _api.AppendItemsAsync(appendOrderId, JsonSerializer.Deserialize<AppendOrderItemsRequest>(body, PosJson.Options)!, key, cancellationToken)
            : await _api.CreateAsync(JsonSerializer.Deserialize<CreateOrderRequest>(body, PosJson.Options)!, key, cancellationToken);

        if (result.Success && result.Data is { } order)
        {
            _drafts.TryDelete(draftKey, key);
            return new DraftRecoveryOutcome(DraftRecoveryResult.Received, ReceivedText(order), order);
        }

        if (result.IsConnectionFailure)
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.StillUnconfirmed, "Not confirmed by the server. Your items are kept; try again when the connection is back.");
        }

        if (result.HasError(ErrorCodes.IdempotencyKeyReused))
        {
            // The key reached the server with a different request: the first attempt may well have been taken. Never send again on a guess.
            var lookup = await CheckStatusAsync(draftKey, cancellationToken);
            return lookup.Result == DraftRecoveryResult.NeverReceived
                ? new DraftRecoveryOutcome(DraftRecoveryResult.StillUnconfirmed, "This send could not be confirmed. Do not send it again: check Orders, or ask a manager.")
                : lookup;
        }

        var message = ApiFailures.Describe(result);
        _drafts.TrySave(draft with { PendingKey = null, PendingRequest = null, PendingIsAppend = false, PendingKind = PendingSendKind.Send, LastError = message }, replacesPendingKey: key);
        return new DraftRecoveryOutcome(DraftRecoveryResult.Refused, message);
    }

    public async Task<DraftRecoveryOutcome> CheckStatusAsync(DraftKey draftKey, CancellationToken cancellationToken = default)
    {
        var draft = _drafts.Load(draftKey);
        if (draft is not { PendingKey: { } key })
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.NeverReceived, "Nothing is waiting for confirmation on this draft.");
        }

        var known = await _api.GetByKeyAsync(key, cancellationToken);
        if (known.Success && known.Data is { } order)
        {
            _drafts.TryDelete(draftKey, key);
            return new DraftRecoveryOutcome(DraftRecoveryResult.Received, ReceivedText(order), order);
        }

        if (known.IsConnectionFailure)
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.StillUnconfirmed, "Not confirmed by the server. Your items are kept; try again when the connection is back.");
        }

        _drafts.TrySave(draft with { PendingKey = null, PendingRequest = null, PendingIsAppend = false, PendingKind = PendingSendKind.Send }, replacesPendingKey: key);
        return new DraftRecoveryOutcome(DraftRecoveryResult.NeverReceived, "The server never received it. Your items are kept; send them when you are ready.");
    }

    private static string ReceivedText(OrderDetailDto order) =>
        order.Status == OrderStatus.Draft
            ? $"Order #{order.OrderNumber} was saved as a held order."
            : $"Order #{order.OrderNumber} was received by the kitchen. Nothing is left to send.";
}
