using System.Text.Json;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Realtime;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Client.Services;

public enum WebConnectionStatus
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
}

/// <summary>
/// The browser's connection to the existing RestaurantHub: JWT via AccessTokenProvider (the hub reads access_token),
/// automatic reconnect that never gives up, and the station group re-joined after every reconnect. Pages subscribe to
/// the same event names the desktop uses (HubEvents).
/// </summary>
/// <remarks>
/// The hub connection gets exactly one handler per event name, receiving the raw JSON; each subscriber's payload is
/// deserialized here for its own type. SignalR binds every argument with the parameter types of the first handler
/// registered for a name, so a page subscribing with JsonElement before the notification router subscribed with
/// OrderProgressEvent made the router's handler fail its cast, and the waiter's bell never got "Order ready".
/// </remarks>
public sealed class WebRealtimeClient : IAsyncDisposable
{
    private readonly IClientHost _host;
    private readonly WebAuthState _auth;
    private readonly ISecureTokenStore? _tokens;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Subscriber>> _subscribers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bound = new(StringComparer.Ordinal);
    private HubConnection? _connection;
    private int? _station;
    // True after the hub was lost or never came up: events published meanwhile were missed, so the next successful
    // connection must make the pages reload their data (the same as an automatic reconnect does).
    private bool _needsResync;
    private readonly SequenceGapDetector _gaps = new();

    /// <param name="tokens">The device's secure store. When it holds this terminal's enrolled id and secret they go on the hub handshake
    /// (SEC-001, the same X-Device-Id / X-Device-Secret headers the desktop sends); a host without a store (tests) sends neither.</param>
    public WebRealtimeClient(IClientHost host, WebAuthState auth, ISecureTokenStore? tokens = null)
    {
        _host = host;
        _auth = auth;
        _tokens = tokens;
    }

    public WebConnectionStatus Status { get; private set; } = WebConnectionStatus.Disconnected;

    public event Action? StatusChanged;

    /// <summary>Raised after an outage ends; pages reload their data from the API in response.</summary>
    public event Func<Task>? Reconnected;

    private async Task<(Guid? DeviceId, string? Secret)> ReadDeviceCredentialAsync()
    {
        if (_tokens is null)
        {
            return (null, null);
        }

        try
        {
            return await _tokens.GetDeviceCredentialAsync();
        }
        catch (Exception)
        {
            return (null, null); // an unreadable store must not keep the live view down; the hub then falls back to the token's device claim
        }
    }

    public async Task StartAsync()
    {
        if (_connection is not null || !_auth.IsSignedIn)
        {
            return;
        }

        var hubUrl = _host.Resolve(HubRoutes.Restaurant);
        if (_station is { } stationAtStart)
        {
            // RT-008: a station-bound kitchen screen is in its station group from the first moment of the connection.
            var withStation = new UriBuilder(hubUrl)
            {
                Query = HubRoutes.StationQuery + "=" + stationAtStart.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            hubUrl = withStation.Uri;
        }

        var (deviceId, deviceSecret) = await ReadDeviceCredentialAsync();
        var connection = new HubConnectionBuilder()
            .WithUrl(hubUrl, options =>
            {
                options.AccessTokenProvider = async () => await _auth.GetAccessTokenAsync();
                if (deviceId is { } id)
                {
                    options.Headers[PosHeaders.DeviceId] = id.ToString();
                }

                // SEC-001: the hub refuses a handshake whose secret does not match the one this terminal was enrolled with.
                if (!string.IsNullOrEmpty(deviceSecret))
                {
                    options.Headers[PosHeaders.DeviceSecret] = deviceSecret;
                }
            })
            .WithAutomaticReconnect(new ForeverRetryPolicy())
            .AddJsonProtocol(options => PosJson.Apply(options.PayloadSerializerOptions))
            .Build();

        connection.Reconnecting += _ => { SetStatus(WebConnectionStatus.Reconnecting); return Task.CompletedTask; };
        connection.Reconnected += async _ =>
        {
            await WaitUntilServerReadyAsync(connection);
            SetStatus(WebConnectionStatus.Connected);
            await RejoinStationAsync();
            BeginSyncStream(connection);
            await RaiseReconnectedAsync();
        };
        connection.Closed += async _ =>
        {
            // Closed for good (e.g. the server refused a deactivated device): try again later unless we signed out.
            SetStatus(WebConnectionStatus.Disconnected);
            _needsResync = _connection is not null; // after sign-out (StopAsync) nothing was missed that a fresh sign-in would not load anyway
            if (_auth.IsSignedIn && _connection is not null)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                await ConnectAsync();
            }
        };

        // RT-006: the sync marks follow every event; a hole (or a server-flagged lost event) reloads the live pages.
        connection.On<SyncMarkEvent>(HubEvents.SyncMark, mark =>
        {
            if (_gaps.Observe(mark) == SequenceVerdict.ResyncNeeded)
            {
                _ = RaiseReconnectedAsync();
            }
        });

        _connection = connection;
        string[] names;
        lock (_gate)
        {
            _bound.Clear();
            names = _subscribers.Keys.ToArray();
        }

        foreach (var name in names)
        {
            Bind(connection, name);
        }

        await ConnectAsync();
    }

    /// <summary>
    /// Calls <paramref name="handler"/> for every <paramref name="eventName"/> the hub sends until the returned handle is
    /// disposed. Works before <see cref="StartAsync"/> too; the subscription is attached when the connection is built.
    /// </summary>
    public IDisposable Subscribe<T>(string eventName, Action<T> handler)
    {
        var subscriber = new Subscriber(typeof(T), payload => handler((T)payload!));
        lock (_gate)
        {
            if (!_subscribers.TryGetValue(eventName, out var list))
            {
                _subscribers[eventName] = list = new List<Subscriber>();
            }

            list.Add(subscriber);
        }

        if (_connection is { } connection)
        {
            Bind(connection, eventName);
        }

        return new Unsubscriber(this, eventName, subscriber);
    }

    /// <summary>Delivers one hub message to every subscriber of the name, each with its own payload type.</summary>
    internal void Dispatch(string eventName, JsonElement payload)
    {
        Subscriber[] targets;
        lock (_gate)
        {
            if (!_subscribers.TryGetValue(eventName, out var list) || list.Count == 0)
            {
                return;
            }

            targets = list.ToArray();
        }

        foreach (var target in targets)
        {
            try
            {
                var value = target.PayloadType == typeof(JsonElement)
                    ? payload
                    : payload.Deserialize(target.PayloadType, PosJson.Options);
                target.Invoke(value);
            }
            catch (Exception ex)
            {
                // One subscriber's bad payload or failing handler must not cost the others their event.
                Console.Error.WriteLine($"HotelPOS realtime: handler for {eventName} failed: {ex.Message}");
            }
        }
    }

    public async Task JoinStationAsync(int? stationId)
    {
        if (_connection is null)
        {
            _station = stationId;
            return;
        }

        if (_station is { } old && old != stationId && _connection.State == HubConnectionState.Connected)
        {
            await _connection.InvokeAsync(HubMethods.LeaveStation, old);
        }

        _station = stationId;
        await RejoinStationAsync();
    }

    public async Task StopAsync()
    {
        if (_connection is { } connection)
        {
            _connection = null;
            _needsResync = false;
            lock (_gate)
            {
                _bound.Clear();
            }

            await connection.DisposeAsync();
            SetStatus(WebConnectionStatus.Disconnected);
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    internal void SetStatus(WebConnectionStatus status)
    {
        if (Status == status)
        {
            return;
        }

        Status = status;
        StatusChanged?.Invoke();
    }

    private void Bind(HubConnection connection, string eventName)
    {
        lock (_gate)
        {
            if (!_bound.Add(eventName))
            {
                return;
            }
        }

        connection.On<JsonElement>(eventName, payload => Dispatch(eventName, payload));
    }

    private void Unsubscribe(string eventName, Subscriber subscriber)
    {
        lock (_gate)
        {
            if (_subscribers.TryGetValue(eventName, out var list))
            {
                list.Remove(subscriber);
            }
        }
    }

    private async Task ConnectAsync()
    {
        if (_connection is not { } connection)
        {
            return;
        }

        SetStatus(Status == WebConnectionStatus.Disconnected ? WebConnectionStatus.Connecting : WebConnectionStatus.Reconnecting);
        try
        {
            await connection.StartAsync();
            await WaitUntilServerReadyAsync(connection);
            SetStatus(WebConnectionStatus.Connected);
            await RejoinStationAsync();
            BeginSyncStream(connection);
            if (_needsResync)
            {
                _needsResync = false;
                await RaiseReconnectedAsync();
            }
        }
        catch (Exception) when (_connection is not null)
        {
            _needsResync = true;
            SetStatus(WebConnectionStatus.Disconnected);
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                await ConnectAsync();
            });
        }
    }

    // RT-009: every handler runs (concurrently) and is awaited; one that throws costs the others nothing. The old
    // `await handler()` on the multicast delegate awaited only the last handler and let the first exception stop the rest.
    private async Task RaiseReconnectedAsync()
    {
        if (Reconnected is not { } multicast)
        {
            return;
        }

        var running = multicast.GetInvocationList().Select(d => RunHandlerAsync((Func<Task>)d)).ToArray();
        await Task.WhenAll(running);
    }

    private static async Task RunHandlerAsync(Func<Task> handler)
    {
        try
        {
            await handler();
        }
        catch (Exception ex)
        {
            // a page failing to refresh must not tear down a healthy connection or stop the other pages
            Console.Error.WriteLine($"HotelPOS realtime: a reconnect handler failed: {ex.Message}");
        }
    }

    private void BeginSyncStream(HubConnection connection)
    {
        _gaps.Reset();
        _ = ReadBaselineAsync(connection);
    }

    private async Task ReadBaselineAsync(HubConnection connection)
    {
        try
        {
            var state = await connection.InvokeAsync<SyncState>(HubMethods.GetSyncState);
            if (state is { Epoch.Length: > 0 })
            {
                _gaps.SetBaselineIfEmpty(state);
            }
        }
        catch (Exception)
        {
            // the first mark becomes the baseline
        }
    }

    // The server joins a connection to its role/user/device groups in OnConnectedAsync, which can finish after the
    // client's StartAsync returned; events published in that gap would be lost. The hub dispatches calls only after
    // OnConnectedAsync completed, so a round trip proves the groups are in place. Best effort: a failure here is
    // handled by the normal reconnect path.
    private static async Task WaitUntilServerReadyAsync(HubConnection connection)
    {
        try
        {
            await connection.InvokeAsync<DateTime>(HubMethods.Ping);
        }
        catch (Exception)
        {
            // ignored: see above
        }
    }

    private async Task RejoinStationAsync()
    {
        if (_station is { } station && _connection is { State: HubConnectionState.Connected } connection)
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    await connection.InvokeAsync(HubMethods.JoinStation, station);
                    return;
                }
                catch (Exception ex)
                {
                    // The server may refuse the subscription (this user has no kitchen permission) or the link may have dropped again.
                    // Either way the connection itself is fine, so this must not mark it Disconnected or trigger a reconnect loop;
                    // RT-008: it is logged and tried once more instead of vanishing.
                    Console.Error.WriteLine($"HotelPOS realtime: could not join station {station} (attempt {attempt + 1}): {ex.Message}");
                    if (connection.State != HubConnectionState.Connected)
                    {
                        return;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }
        }
    }

    private sealed record Subscriber(Type PayloadType, Action<object?> Invoke);

    private sealed class Unsubscriber : IDisposable
    {
        private readonly WebRealtimeClient _owner;
        private readonly string _eventName;
        private Subscriber? _subscriber;

        public Unsubscriber(WebRealtimeClient owner, string eventName, Subscriber subscriber)
        {
            _owner = owner;
            _eventName = eventName;
            _subscriber = subscriber;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _subscriber, null) is { } subscriber)
            {
                _owner.Unsubscribe(_eventName, subscriber);
            }
        }
    }

    private sealed class ForeverRetryPolicy : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
            TimeSpan.FromSeconds(Math.Min(30, 1 + (retryContext.PreviousRetryCount * 2)));
    }
}
