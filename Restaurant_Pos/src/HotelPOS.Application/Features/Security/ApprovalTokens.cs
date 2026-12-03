using System.Collections.Concurrent;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;

namespace HotelPOS.Application.Features.Security;

// Short-lived, single-use approval tokens, kept in memory: a server restart simply makes the manager approve again.
//
// Phase 12 (SEC-006): a token is bound to WHO asked for it (the signed-in requester) and the terminal they asked from, and - when
// the request named one - to the entity it approves (for example the bill id). A token stolen from a log or another terminal
// is useless to anybody else, and a token for bill 12 cannot be spent on bill 13.
internal sealed class ApprovalTokens
{
    private static readonly ConcurrentDictionary<string, StoredApprovalToken> Tokens = new(StringComparer.Ordinal);

    private readonly IClock _clock;

    public ApprovalTokens(IClock clock)
    {
        _clock = clock;
    }

    public void Store(string token, StoredApprovalToken stored)
    {
        var now = _clock.UtcNow;
        foreach (var (key, value) in Tokens)
        {
            if (value.ExpiresAtUtc <= now)
            {
                Tokens.TryRemove(key, out _);
            }
        }

        Tokens[token] = stored;
    }

    // The caller (requester) and device are those of the request that spends the token; entityId is the entity the action is for
    // (null when the call site does not name one). A mismatch is rejected WITHOUT spending the token, so the rightful holder can still use it.
    public Task<Result<int>> ValidateAsync(
        string token,
        string expectedActionType,
        int? requesterUserId = null,
        Guid? deviceId = null,
        int? entityId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return Task.FromResult<Result<int>>(AppErrors.ApprovalRequired(expectedActionType));
        }

        if (!Tokens.TryGetValue(token, out var stored)
            || !string.Equals(stored.ActionType, expectedActionType.Trim(), StringComparison.OrdinalIgnoreCase)
            || (stored.RequesterUserId is { } boundUser && boundUser != requesterUserId)
            || (stored.DeviceId is { } boundDevice && boundDevice != deviceId)
            || (stored.EntityId is { } boundEntity && boundEntity != entityId)
            || !Tokens.TryRemove(token, out stored))
        {
            return Task.FromResult<Result<int>>(AppErrors.ApprovalInvalid());
        }

        if (stored.ExpiresAtUtc < _clock.UtcNow)
        {
            return Task.FromResult<Result<int>>(AppErrors.ApprovalInvalid());
        }

        return Task.FromResult<Result<int>>(stored.ApproverId);
    }
}

internal sealed record StoredApprovalToken(
    int ApproverId,
    string ApproverUsername,
    string ApproverDisplayName,
    string ActionType,
    DateTime ExpiresAtUtc,
    int? RequesterUserId = null,
    Guid? DeviceId = null,
    int? EntityId = null);

// SEC-006: wrong approver passwords are counted here, NOT on the approver's login lockout. Before, anyone who could reach the
// anonymous approval endpoint could lock a manager out of signing in mid-service. Now an approval lock only blocks further
// approval attempts for that username (in memory; a restart clears it). Same threshold and minutes as the login lockout settings.
internal sealed class ApprovalFailureCounter
{
    private readonly ConcurrentDictionary<string, (int Count, DateTime? LockedUntil)> _state = new(StringComparer.Ordinal);

    public bool IsLocked(string normalizedUsername, DateTime nowUtc) =>
        _state.TryGetValue(normalizedUsername, out var s) && s.LockedUntil is { } until && until > nowUtc;

    // Returns true when this failure locks the approver out of approvals.
    public bool RecordFailure(string normalizedUsername, DateTime nowUtc, int threshold, TimeSpan lockFor)
    {
        var locked = false;
        _state.AddOrUpdate(
            normalizedUsername,
            _ =>
            {
                locked = threshold <= 1;
                return (1, locked ? nowUtc + lockFor : null);
            },
            (_, old) =>
            {
                var expired = old.LockedUntil is { } until && until <= nowUtc;
                var count = (expired ? 0 : old.Count) + 1;
                locked = count >= threshold;
                return locked ? (0, nowUtc + lockFor) : (count, null);
            });
        return locked;
    }

    public void Reset(string normalizedUsername) => _state.TryRemove(normalizedUsername, out _);
}
