using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Realtime;
using Microsoft.AspNetCore.SignalR;

namespace HotelPOS.Api.Hubs;

public sealed class SignalRRealtimeNotifier : IRealtimeNotifier
{
    // A stuck connection must not hold every other publisher (the sends are serialized so marks stay in order).
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    private readonly IHubContext<RestaurantHub> _hub;
    private readonly ILogger<SignalRRealtimeNotifier> _logger;
    private readonly RealtimeSequencer _sequencer;
    private readonly ConnectionTracker _tracker;
    private readonly SemaphoreSlim _order = new(1, 1);

    public SignalRRealtimeNotifier(
        IHubContext<RestaurantHub> hub,
        ConnectionTracker tracker,
        ILogger<SignalRRealtimeNotifier> logger,
        RealtimeSequencer? sequencer = null)
    {
        _hub = hub;
        _tracker = tracker;
        _logger = logger;
        _sequencer = sequencer ?? new RealtimeSequencer();
    }

    public async Task PublishAsync(string eventName, object payload, RealtimeAudience audience, CancellationToken cancellationToken = default)
    {
        // Phase 17: number + send + mark under one lock, so every client sees the marks in order with no holes.
        await _order.WaitAsync(CancellationToken.None);
        try
        {
            var sequence = _sequencer.Next();
            var delivered = await SendEventAsync(eventName, Stamp(payload, sequence), audience, cancellationToken);
            await SendMarkAsync(eventName, sequence, resync: !delivered);
        }
        finally
        {
            _order.Release();
        }
    }

    // Envelope: events derived from RealtimeEvent carry Epoch + Sequence (optional fields, older clients ignore them).
    private object Stamp(object payload, long sequence) =>
        payload is RealtimeEvent realtimeEvent
            ? realtimeEvent with { Epoch = _sequencer.Epoch, Sequence = sequence }
            : payload;

    private async Task<bool> SendEventAsync(string eventName, object payload, RealtimeAudience audience, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);

            if (audience.Everyone)
            {
                await _hub.Clients.All.SendAsync(eventName, payload, timeout.Token);
                return true;
            }

            var groups = audience.Roles.Select(HubGroups.Role)
                .Concat(audience.Permissions.Select(HubGroups.Permission))
                .Concat(audience.UserIds.Select(HubGroups.User))
                .Concat(audience.StationIds.Select(HubGroups.Station))
                .Concat(audience.DeviceIds.Select(HubGroups.Device))
                .Distinct()
                .ToList();

            // One send to the UNION of the connections in those groups: Clients.Groups(...) sends one copy per group, so a
            // connection that is in a role group AND a permission group (every connection since Phase 12) got the event twice.
            // The sequence stamp is per event, never per copy. Authorisation is unchanged: only members of a target group.
            var connections = _tracker.ConnectionIdsInAny(groups);
            if (connections.Count > 0)
            {
                await _hub.Clients.Clients(connections).SendAsync(eventName, payload, timeout.Token);
            }

            return true;
        }
        catch (Exception ex)
        {
            // The database is the source of truth; the mark that follows is flagged Resync so every client reloads.
            _logger.LogWarning(ex, "Failed to publish real-time event {EventName}", eventName);
            return false;
        }
    }

    private async Task SendMarkAsync(string eventName, long sequence, bool resync)
    {
        try
        {
            using var timeout = new CancellationTokenSource(SendTimeout);
            await _hub.Clients.All.SendAsync(
                HubEvents.SyncMark,
                new SyncMarkEvent
                {
                    Epoch = _sequencer.Epoch,
                    Sequence = sequence,
                    EventName = eventName,
                    Resync = resync,
                    OccurredAtUtc = DateTime.UtcNow,
                },
                timeout.Token);
        }
        catch (Exception ex)
        {
            // A client that misses a mark sees the hole at the next one and reloads.
            _logger.LogWarning(ex, "Failed to publish the sync mark {Sequence}", sequence);
        }
    }
}
