using System.Text.Json;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Desktop.Services.Realtime;

public enum ConnectionStatus
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
}

// Phase 17 (RT-006): raised through IRealtimeClient.Reconnected when the sync marks show that events were lost while the
// connection stayed up (or the server restarted). Subscribers reload exactly as after a reconnect; the shell shows no
// "Reconnected" bell entry for it.
public sealed class RealtimeResyncEventArgs : EventArgs
{
    public RealtimeResyncEventArgs(string reason)
    {
        Reason = reason;
    }

    public string Reason { get; }
}

public interface IRealtimeClient
{
    ConnectionStatus Status { get; }

    event EventHandler<ConnectionStatus>? StatusChanged;

    event EventHandler? Reconnected;

    Task StartAsync();

    Task StopAsync();

    IDisposable Subscribe<T>(string eventName, Action<T> handler);

    // Remembered and joined again after every reconnect; null leaves the station.
    Task SetStationAsync(int? stationId);
}

public sealed class RealtimeClient : IRealtimeClient, IAsyncDisposable
{
    private static readonly TimeSpan[] ConnectDelays =
    {
        TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15),
    };

    private readonly IClientSettingsService _settings;
    private readonly ITokenRefresher _tokens;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<RealtimeClient> _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, List<Action<JsonElement>>> _handlers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _registeredOnConnection = new(StringComparer.Ordinal);

    private HubConnection? _connection;
    private CancellationTokenSource? _lifetime;
    private bool _hadOutage;
    private int? _stationId;
    private readonly SequenceGapDetector _gaps = new();
    private IDictionary<string, string>? _headers;
    private readonly HotelPOS.Desktop.Services.Configuration.ISecureStore? _secureStore;

    public RealtimeClient(
        IClientSettingsService settings,
        ITokenRefresher tokens,
        IUiDispatcher dispatcher,
        ILogger<RealtimeClient> logger,
        HotelPOS.Desktop.Services.Configuration.ISecureStore? secureStore = null)
    {
        _secureStore = secureStore;
        _settings = settings;
        _tokens = tokens;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    public event EventHandler<ConnectionStatus>? StatusChanged;

    public event EventHandler? Reconnected;

    public ConnectionStatus Status { get; private set; } = ConnectionStatus.Disconnected;

    public Task StartAsync()
    {
        lock (_gate)
        {
            if (_lifetime is not null)
            {
                return Task.CompletedTask;
            }

            _lifetime = new CancellationTokenSource();
            _connection = Build();
            _hadOutage = false;
            _registeredOnConnection.Clear();
            foreach (var eventName in _handlers.Keys)
            {
                Register(_connection, eventName);
            }
        }

        var connection = _connection;
        var token = _lifetime.Token;
        _ = Task.Run(() => ConnectLoopAsync(connection, token));
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        HubConnection? connection;
        lock (_gate)
        {
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
            connection = _connection;
            _connection = null;
        }

        if (connection is not null)
        {
            try
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error while closing the hub connection");
            }
        }

        SetStatus(ConnectionStatus.Disconnected);
    }

    public IDisposable Subscribe<T>(string eventName, Action<T> handler)
    {
        void Wrapper(JsonElement payload)
        {
            T? value;
            try
            {
                value = payload.Deserialize<T>(PosJson.Options);
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "Ignoring malformed {Event} payload", eventName);
                return;
            }

            if (value is not null)
            {
                _dispatcher.Post(() => handler(value));
            }
        }

        lock (_gate)
        {
            if (!_handlers.TryGetValue(eventName, out var list))
            {
                list = new List<Action<JsonElement>>();
                _handlers[eventName] = list;
            }

            list.Add(Wrapper);
            if (_connection is not null)
            {
                Register(_connection, eventName);
            }
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                if (_handlers.TryGetValue(eventName, out var list))
                {
                    list.Remove(Wrapper);
                }
            }
        });
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private HubConnection Build()
    {
        var hubPath = HubRoutes.Restaurant.TrimStart('/');
        if (_stationId is { } stationAtBuild)
        {
            // RT-008: a station-bound screen is in its station group from the first moment of the connection.
            hubPath += "?" + HubRoutes.StationQuery + "=" + stationAtBuild.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var hubUrl = new Uri(new Uri(_settings.Current.ApiBaseUrl.TrimEnd('/') + "/"), hubPath);
        var connection = new HubConnectionBuilder()
            .WithUrl(hubUrl, options =>
            {
                options.AccessTokenProvider = () => _tokens.GetValidAccessTokenAsync();
                _headers = options.Headers;
                if (_stationId is { } station)
                {
                    options.Headers[HubRoutes.StationHeader] = station.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                if (_settings.Current.DeviceId is { } deviceId)
                {
                    options.Headers[PosHeaders.DeviceId] = deviceId.ToString();
                }

                // Phase 12 gap (SEC-001): the hub checks it against the terminal's enrolled secret (DPAPI, stored by the sign-in).
                if (_secureStore?.Load(HotelPOS.Desktop.Modules.Auth.LoginViewModel.DeviceSecretKey) is { Length: > 0 } secret)
                {
                    options.Headers[PosHeaders.DeviceSecret] = secret;
                }
            })
            .WithAutomaticReconnect(new ForeverRetryPolicy())
            .AddJsonProtocol(options => PosJson.Apply(options.PayloadSerializerOptions))
            .Build();

        connection.ServerTimeout = TimeSpan.FromSeconds(30);
        connection.On<SyncMarkEvent>(HubEvents.SyncMark, OnSyncMark);
        connection.Reconnecting += error =>
        {
            _logger.LogWarning("Real-time connection lost, reconnecting: {Error}", error?.Message);
            _hadOutage = true;
            SetStatus(ConnectionStatus.Reconnecting);
            return Task.CompletedTask;
        };
        connection.Reconnected += _ =>
        {
            _logger.LogInformation("Real-time connection restored");
            OnConnected();
            return Task.CompletedTask;
        };
        connection.Closed += error =>
        {
            CancellationToken token;
            lock (_gate)
            {
                if (_lifetime is null || !ReferenceEquals(connection, _connection))
                {
                    return Task.CompletedTask;
                }

                token = _lifetime.Token;
            }

            _logger.LogWarning("Real-time connection closed: {Error}", error?.Message);
            _hadOutage = true;
            SetStatus(ConnectionStatus.Disconnected);
            _ = Task.Run(() => ConnectLoopAsync(connection, token));
            return Task.CompletedTask;
        };

        return connection;
    }

    private async Task ConnectLoopAsync(HubConnection connection, CancellationToken cancellationToken)
    {
        var attempt = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                SetStatus(_hadOutage ? ConnectionStatus.Reconnecting : ConnectionStatus.Connecting);
                await connection.StartAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Real-time connection established");
                OnConnected();
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _hadOutage = true;
                SetStatus(ConnectionStatus.Disconnected);
                var delay = ConnectDelays[Math.Min(attempt++, ConnectDelays.Length - 1)];
                _logger.LogWarning("Real-time connection failed ({Error}); retrying in {Delay}s", ex.Message, delay.TotalSeconds);
                try
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    public async Task SetStationAsync(int? stationId)
    {
        var previous = _stationId;
        _stationId = stationId;
        KeepStationHeaderCurrent(stationId);
        if (previous == stationId || _connection is not { State: HubConnectionState.Connected } connection)
        {
            return;
        }

        try
        {
            if (previous is { } old)
            {
                await connection.InvokeAsync(HubMethods.LeaveStation, old).ConfigureAwait(false);
            }

            if (stationId is { } station)
            {
                await connection.InvokeAsync(HubMethods.JoinStation, station).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not change the kitchen station on the hub; it is applied at the next reconnect");
        }
    }

    private void OnConnected()
    {
        // The server already joined the station named in the connection URL/header (RT-008); asking again is
        // harmless and covers a server that predates it. A failure is logged and retried once, not swallowed.
        if (_stationId is { } stationId && _connection is { } connection)
        {
            _ = JoinStationWithRetryAsync(connection, stationId);
        }

        // New stream: the first mark (or the GetSyncState answer) becomes the baseline; the reconnect itself reloads the pages.
        _gaps.Reset();
        if (_connection is { } syncConnection)
        {
            _ = ReadSyncBaselineAsync(syncConnection);
        }

        SetStatus(ConnectionStatus.Connected);
        if (_hadOutage)
        {
            _hadOutage = false;
            _dispatcher.Post(() => Reconnected?.Invoke(this, EventArgs.Empty));
        }
    }

    private async Task JoinStationWithRetryAsync(HubConnection connection, int stationId)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await connection.InvokeAsync(HubMethods.JoinStation, stationId).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not join station {StationId} (attempt {Attempt})", stationId, attempt + 1);
                if (connection.State != HubConnectionState.Connected)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
        }
    }

    private async Task ReadSyncBaselineAsync(HubConnection connection)
    {
        try
        {
            var state = await connection.InvokeAsync<SyncState>(HubMethods.GetSyncState).ConfigureAwait(false);
            if (state is { Epoch.Length: > 0 })
            {
                _gaps.SetBaselineIfEmpty(state);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the sync baseline; the first sync mark becomes it");
        }
    }

    private void OnSyncMark(SyncMarkEvent mark)
    {
        if (_gaps.Observe(mark) != SequenceVerdict.ResyncNeeded)
        {
            return;
        }

        _logger.LogWarning("Real-time events were missed (sequence {Sequence}, resync flag {Resync}); reloading the open pages", mark.Sequence, mark.Resync);
        _dispatcher.Post(() => Reconnected?.Invoke(this, new RealtimeResyncEventArgs(mark.Resync ? "server-flagged" : "gap")));
    }

    private void KeepStationHeaderCurrent(int? stationId)
    {
        if (_headers is not { } headers)
        {
            return;
        }

        try
        {
            if (stationId is { } station)
            {
                headers[HubRoutes.StationHeader] = station.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                headers.Remove(HubRoutes.StationHeader);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            // Read-only once the connection is built on this runtime: the awaited JoinStation after connect covers it.
        }
    }

    private void Register(HubConnection connection, string eventName)
    {
        if (!_registeredOnConnection.Add(eventName))
        {
            return;
        }

        connection.On<JsonElement>(eventName, payload =>
        {
            List<Action<JsonElement>> handlers;
            lock (_gate)
            {
                handlers = _handlers.TryGetValue(eventName, out var list) ? list.ToList() : new List<Action<JsonElement>>();
            }

            foreach (var handler in handlers)
            {
                handler(payload);
            }
        });
    }

    private void SetStatus(ConnectionStatus status)
    {
        if (Status == status)
        {
            return;
        }

        Status = status;
        _dispatcher.Post(() => StatusChanged?.Invoke(this, status));
    }

    private sealed class ForeverRetryPolicy : IRetryPolicy
    {
        private static readonly TimeSpan[] Delays =
        {
            TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10),
        };

        public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
            retryContext.PreviousRetryCount < Delays.Length ? Delays[retryContext.PreviousRetryCount] : TimeSpan.FromSeconds(15);
    }

    private sealed class Subscription : IDisposable
    {
        private Action? _dispose;

        public Subscription(Action dispose)
        {
            _dispose = dispose;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _dispose, null)?.Invoke();
        }
    }
}
