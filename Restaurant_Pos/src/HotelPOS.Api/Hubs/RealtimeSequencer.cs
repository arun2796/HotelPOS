using HotelPOS.Contracts.Realtime;

namespace HotelPOS.Api.Hubs;

// Phase 17 (RT-006): the per-restaurant event counter. One API process serves one restaurant, so one counter is
// enough; the epoch changes at every start so a client can tell "the server restarted" from "I missed events".
public sealed class RealtimeSequencer
{
    private long _last;

    public string Epoch { get; } = Guid.NewGuid().ToString("N");

    public long Last => Interlocked.Read(ref _last);

    public long Next() => Interlocked.Increment(ref _last);

    public SyncState Current() => new(Epoch, Last);
}
