namespace HotelPOS.Contracts.Realtime;

// Phase 17 (RT-006): after every hub event the server broadcasts a tiny SyncMark to EVERY connection. Event payloads
// go only to their audience, so a per-event number would show gaps for events a client was never meant to get; the
// marks are contiguous for all clients, so a hole between two marks (or a mark flagged Resync) means something was lost.
public sealed record SyncMarkEvent
{
    // Identifies one server run: the counter restarts at 1 whenever the API restarts.
    public string Epoch { get; init; } = string.Empty;

    // Monotonically increasing per restaurant (one API process serves one restaurant).
    public long Sequence { get; init; }

    // The event this mark follows (diagnostics only).
    public string EventName { get; init; } = string.Empty;

    // True when the server could not deliver that event to everyone it was meant for.
    public bool Resync { get; init; }

    public DateTime OccurredAtUtc { get; init; }
}

// Returned by the hub method GetSyncState (the baseline a client reads after it connects).
public sealed record SyncState(string Epoch, long Sequence);

public enum SequenceVerdict
{
    // First mark seen, a duplicate, or the next number: nothing to do.
    Ok = 0,

    // A mark was missed, the server restarted, or the server flagged a lost event: reload everything.
    ResyncNeeded = 1,
}

// Client side: feed every SyncMark in, reload the live pages when it answers ResyncNeeded. Thread safe.
public sealed class SequenceGapDetector
{
    private readonly object _gate = new();
    private string? _epoch;
    private long _last;

    public SequenceVerdict Observe(SyncMarkEvent mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        lock (_gate)
        {
            if (_epoch is null)
            {
                _epoch = mark.Epoch;
                _last = mark.Sequence;
                return mark.Resync ? SequenceVerdict.ResyncNeeded : SequenceVerdict.Ok;
            }

            if (!string.Equals(_epoch, mark.Epoch, StringComparison.Ordinal))
            {
                _epoch = mark.Epoch;
                _last = mark.Sequence;
                return SequenceVerdict.ResyncNeeded;
            }

            if (mark.Sequence <= _last)
            {
                return SequenceVerdict.Ok; // late or duplicate delivery
            }

            var gap = mark.Sequence != _last + 1;
            _last = mark.Sequence;
            return gap || mark.Resync ? SequenceVerdict.ResyncNeeded : SequenceVerdict.Ok;
        }
    }

    // Sets the baseline only when no mark has been seen yet (the answer to GetSyncState can arrive after the first mark).
    public void SetBaselineIfEmpty(SyncState state)
    {
        lock (_gate)
        {
            if (_epoch is null)
            {
                _epoch = state.Epoch;
                _last = state.Sequence;
            }
        }
    }

    // A reconnect starts a new stream: the baseline is read again (or the first mark after it becomes the baseline).
    public void Reset(SyncState? state = null)
    {
        lock (_gate)
        {
            _epoch = state?.Epoch;
            _last = state?.Sequence ?? 0;
        }
    }
}
