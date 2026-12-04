using System.Text.Json;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;

namespace HotelPOS.Client.Services;

/// <summary>
/// What the draft list does with a send that may or may not have reached the server (DRF-006): Retry replays the stored request with
/// the same Idempotency-Key and the same body; Check status asks the server what became of the key (GET api/orders/by-key/{key}).
/// Neither ever mints a new key.
/// </summary>
public sealed class DraftRecovery
{
    private readonly DraftStore _drafts;
    private readonly WaiterApi _api;
    private readonly IdempotentSender _sender;

    public DraftRecovery(DraftStore drafts, WaiterApi api, IdempotentSender sender)
    {
        _drafts = drafts;
        _api = api;
        _sender = sender;
    }

    public async Task<DraftRecoveryOutcome> RetryAsync(DraftKey draftKey)
    {
        var draft = await _drafts.LoadAsync(draftKey);
        if (draft is not { PendingKey: { } key })
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.NeverReceived, "Nothing is waiting for confirmation on this draft.");
        }

        if (draft.PendingRequest is not { } body)
        {
            // A key left over from before requests were stored: the body cannot be replayed, so ask what became of it.
            return await CheckStatusAsync(draftKey);
        }

        var result = draft.PendingIsAppend && (draft.OrderId ?? draftKey.OrderId) is { } appendOrderId
            ? await _sender.SendAsync(key, (k, ct) => _api.AppendItemsAsync(appendOrderId, JsonSerializer.Deserialize<AppendOrderItemsRequest>(body, PosJson.Options)!, k, ct))
            : await _sender.SendAsync(key, (k, ct) => _api.CreateOrderAsync(JsonSerializer.Deserialize<CreateOrderRequest>(body, PosJson.Options)!, k, ct));

        if (result.Success && result.Data is { } order)
        {
            await _drafts.TryRemoveAsync(draftKey, key);
            return new DraftRecoveryOutcome(DraftRecoveryResult.Received, ReceivedText(order), order);
        }

        if (result.IsTransient)
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.StillUnconfirmed, "Not confirmed by the server. Your items are kept; try again when the connection is back.");
        }

        if (result.ErrorCode == ErrorCodes.IdempotencyKeyReused)
        {
            // The key reached the server with a different request: the first attempt may well have been taken. Never send again on a guess.
            var lookup = await CheckStatusAsync(draftKey);
            return lookup.Result == DraftRecoveryResult.NeverReceived
                ? new DraftRecoveryOutcome(DraftRecoveryResult.StillUnconfirmed, "This send could not be confirmed. Do not send it again: check My orders, or ask a manager.")
                : lookup;
        }

        var message = result.IsConflict ? WaiterApi.ConflictMessage : result.Message;
        await _drafts.TrySaveAsync(draft with { PendingKey = null, PendingRequest = null, PendingIsAppend = false, PendingKind = PendingSendKind.Send, LastError = message }, replacesPendingKey: key);
        return new DraftRecoveryOutcome(DraftRecoveryResult.Refused, message);
    }

    public async Task<DraftRecoveryOutcome> CheckStatusAsync(DraftKey draftKey)
    {
        var draft = await _drafts.LoadAsync(draftKey);
        if (draft is not { PendingKey: { } key })
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.NeverReceived, "Nothing is waiting for confirmation on this draft.");
        }

        var known = await _api.GetOrderByKeyAsync(key);
        if (known.Success && known.Data is { } order)
        {
            await _drafts.TryRemoveAsync(draftKey, key);
            return new DraftRecoveryOutcome(DraftRecoveryResult.Received, ReceivedText(order), order);
        }

        if (known.IsTransient)
        {
            return new DraftRecoveryOutcome(DraftRecoveryResult.StillUnconfirmed, "Not confirmed by the server. Your items are kept; try again when the connection is back.");
        }

        await _drafts.TrySaveAsync(draft with { PendingKey = null, PendingRequest = null, PendingIsAppend = false, PendingKind = PendingSendKind.Send }, replacesPendingKey: key);
        return new DraftRecoveryOutcome(DraftRecoveryResult.NeverReceived, "The server never received it. Your items are kept; send them when you are ready.");
    }

    private static string ReceivedText(OrderDetailDto order) =>
        order.Status == OrderStatus.Draft
            ? $"Order #{order.OrderNumber} was saved as a held order (My orders → Held)."
            : $"Order #{order.OrderNumber} was received by the kitchen. Nothing is left to send.";
}
