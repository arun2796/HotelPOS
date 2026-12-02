using HotelPOS.Contracts.Orders;

namespace HotelPOS.Contracts.Drafts;

public enum DraftRecoveryResult
{
    /// <summary>The server has the order: the draft is gone, nothing is left to send.</summary>
    Received,

    /// <summary>No answer yet (offline, timeout): the draft keeps its key and its request.</summary>
    StillUnconfirmed,

    /// <summary>The server never saw the send: the draft is an ordinary unsent draft again.</summary>
    NeverReceived,

    /// <summary>The server refused it for a definite reason: the items are kept, the draft shows the message.</summary>
    Refused,
}

/// <summary>What Retry or Check status on a draft that is waiting for confirmation came to (the same on both clients).</summary>
public sealed record DraftRecoveryOutcome(DraftRecoveryResult Result, string Message, OrderDetailDto? Order = null);
