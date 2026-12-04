using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Tables;

public sealed partial class TableMapSectionViewModel : ObservableObject
{
    public TableMapSectionViewModel(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public int Id { get; }

    public string Name { get; }

    public ObservableCollection<TableTileViewModel> Tables { get; } = new();

    [ObservableProperty]
    private bool _isVisible = true;

    /// <summary>Tables with floor-plan coordinates, drawn on the read-only canvas.</summary>
    public ObservableCollection<TableTileViewModel> PlacedTables { get; } = new();

    public bool HasPlacedTables => PlacedTables.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    private bool _useCanvas;

    public bool ShowList => !UseCanvas;

    public int CanvasWidth => Math.Max(600, PlacedTables.Count == 0 ? 0 : PlacedTables.Max(t => t.PlanX + t.PlanWidth) + 24);

    public int CanvasHeight => Math.Max(300, PlacedTables.Count == 0 ? 0 : PlacedTables.Max(t => t.PlanY + t.PlanHeight) + 24);

    /// <summary>The canvas replaces the tile list only in Map mode and only when at least one table is placed.</summary>
    public static bool ShouldUseCanvas(bool mapMode, bool hasPlacedTables) => mapMode && hasPlacedTables;

    public void Refresh(bool mapMode)
    {
        PlacedTables.Clear();
        foreach (var table in Tables.Where(t => t.IsPlaced))
        {
            PlacedTables.Add(table);
        }

        OnPropertyChanged(nameof(HasPlacedTables));
        OnPropertyChanged(nameof(CanvasWidth));
        OnPropertyChanged(nameof(CanvasHeight));
        UseCanvas = ShouldUseCanvas(mapMode, HasPlacedTables);
    }
}

public sealed record SectionFilter(int? SectionId, string Name);

public sealed partial class TableMapViewModel : ViewModelBase, INavigationAware, IRefreshable, IDisposable
{
    private readonly IFloorApi _floorApi;
    private readonly IRealtimeClient _realtime;
    private readonly INavigationService _navigation;
    private readonly Dictionary<int, TableTileViewModel> _tiles = new();
    private readonly List<IDisposable> _subscriptions = new();
    private int? _selectAfterLoad;
    private CancellationTokenSource? _timer;
    private TimeSpan _serverClockOffset;
    private int _refreshing;
    private int _dirty;
    private RefreshCoordinator? _coordinator;
    private readonly IUserPreferences? _preferences;

    public const string ListMode = "List";
    public const string MapMode = "Map";
    public const string MyTablesMode = "My Tables";
    public const string OverviewMode = "Order Overview";

    public IReadOnlyList<string> ViewModes { get; } = new[] { ListMode, MapMode, MyTablesMode, OverviewMode };

    /// <summary>"List", "Map", "My Tables", or "Order Overview". List/Map choice is remembered per terminal.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMapMode), nameof(IsStandardFloorMode), nameof(IsMyTablesMode), nameof(IsOverviewMode))]
    private string _viewMode;

    public bool IsMapMode => ViewMode == MapMode;
    public bool IsMyTablesMode => ViewMode == MyTablesMode;
    public bool IsOverviewMode => ViewMode == OverviewMode;
    public bool IsStandardFloorMode => !IsMyTablesMode && !IsOverviewMode;

    partial void OnViewModeChanged(string value)
    {
        if (_preferences is not null && (value == ListMode || value == MapMode))
        {
            _preferences.TableMapMode = value;
        }

        if (value == MyTablesMode || value == OverviewMode)
        {
            SelectedTable = null;
            IsPickerOpen = false;
        }

        foreach (var section in Sections)
        {
            section.Refresh(IsMapMode);
        }

        if (value == MyTablesMode)
        {
            _ = RefreshMyTablesAsync();
        }
        else if (value == OverviewMode)
        {
            _ = Overview.RefreshAsync();
        }
    }

    public TableMapViewModel(
        IFloorApi floorApi,
        IOrdersApi ordersApi,
        ILocalDraftStore drafts,
        IRealtimeClient realtime,
        INavigationService navigation,
        IAuthSession session,
        IDialogService dialogs,
        INotificationService notifications,
        IReservationsApi? reservationsApi = null,
        IUserPreferences? preferences = null,
        IDocumentPrinter? printer = null)
    {
        _preferences = preferences;
        _viewMode = preferences?.TableMapMode == ListMode ? ListMode : MapMode;
        _floorApi = floorApi;
        _realtime = realtime;
        _navigation = navigation;
        var roles = session.User?.Roles ?? Array.Empty<string>();
        var isManager = roles.Contains(Roles.Manager) || roles.Contains(Roles.Admin);
        CanTakeOrders = roles.Contains(Roles.Waiter) || roles.Contains(Roles.Cashier) || isManager;
        Details = new TableDetailsViewModel(floorApi, ordersApi, drafts, navigation, dialogs, notifications, ApplyTable, RefreshAsync, CanTakeOrders, isManager,
            roles.Contains(Roles.Cashier), reservationsApi, () => _tiles.Values, printer,
            canConfirmPickup: roles.Contains(Roles.Waiter) || roles.Contains(Roles.Manager),
            currentUserId: session.User?.Id);
        Overview = new TableOrderOverviewViewModel(floorApi, OpenFromOverviewAsync);
    }

    public ObservableCollection<TableMapSectionViewModel> Sections { get; } = new();

    public ObservableCollection<SectionFilter> Filters { get; } = new();

    public TableDetailsViewModel Details { get; }

    public TableOrderOverviewViewModel Overview { get; }

    public ObservableCollection<HotelPOS.Desktop.Modules.Dashboard.MyTableRow> MyTables { get; } = new();

    [ObservableProperty]
    private string _myTablesSummary = "No active tables assigned to you.";

    public bool HasMyTables => MyTables.Count > 0;
    public bool HasNoMyTables => MyTables.Count == 0 && !IsBusy && ErrorMessage is null;

    [ObservableProperty]
    private SectionFilter? _selectedFilter;

    [ObservableProperty]
    private TableTileViewModel? _selectedTable;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    public bool IsEmpty => _tiles.Count == 0 && !IsBusy && ErrorMessage is null;

    public DateTime ServerNowUtc => DateTime.UtcNow + _serverClockOffset;

    public IReadOnlyCollection<TableTileViewModel> AllTables => _tiles.Values;

    public bool CanTakeOrders { get; }

    [RelayCommand]
    private Task NewTakeawayOrderAsync() =>
        _navigation.NavigateToPageAsync<OrderBuilderViewModel>(
            new OrderBuilderContext(null, string.Empty, OrderBuilderMode.NewOrder, 1, OrderType: OrderType.Takeaway));

    [RelayCommand]
    private Task NewDeliveryOrderAsync() =>
        _navigation.NavigateToPageAsync<OrderBuilderViewModel>(
            new OrderBuilderContext(null, string.Empty, OrderBuilderMode.NewOrder, 1, OrderType: OrderType.Delivery));

    public async Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is int tableIdParam)
        {
            _selectAfterLoad = tableIdParam;
        }
        else if (parameter is string mode && ViewModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            ViewMode = ViewModes.First(m => string.Equals(m, mode, StringComparison.OrdinalIgnoreCase));
        }

        _subscriptions.Add(_realtime.Subscribe<TableStatusChangedEvent>(HubEvents.TableStatusChanged, OnTableStatusChanged));
        _subscriptions.Add(_realtime.Subscribe<ChairStatusChangedEvent>(HubEvents.ChairStatusChanged, OnChairStatusChanged));
        _subscriptions.Add(_realtime.Subscribe<OrderCreatedEvent>(HubEvents.OrderCreated, e => OnOrderChanged(e.OrderId)));
        _subscriptions.Add(_realtime.Subscribe<OrderUpdatedEvent>(HubEvents.OrderUpdated, e => OnOrderChanged(e.OrderId)));
        _subscriptions.Add(_realtime.Subscribe<OrderCancelledEvent>(HubEvents.OrderCancelled, e => OnOrderChanged(e.OrderId)));
        _subscriptions.Add(_realtime.Subscribe<BillUpdatedEvent>(HubEvents.BillUpdated, e => OnOrderChanged(e.OrderId)));
        _subscriptions.Add(_realtime.Subscribe<RealtimeNotice>(HubEvents.PaymentCompleted, _ => RefreshActiveSecondaryViews()));
        _subscriptions.Add(_realtime.Subscribe<KitchenTicketUpdatedEvent>(HubEvents.KitchenTicketUpdated, e => OnOrderChanged(e.OrderId)));
        foreach (var progress in new[] { HubEvents.OrderAccepted, HubEvents.OrderPreparing, HubEvents.OrderReady, HubEvents.OrderServed })
        {
            _subscriptions.Add(_realtime.Subscribe<OrderProgressEvent>(progress, e => OnOrderChanged(e.OrderId)));
        }
        _subscriptions.Add(_realtime.Subscribe<FloorLayoutChangedEvent>(HubEvents.FloorLayoutChanged, change => RequestRefresh()));
        _subscriptions.Add(_realtime.Subscribe<TableGroupChangedEvent>(HubEvents.TableGroupChanged, change => RequestRefresh()));
        _timer = new CancellationTokenSource();
        _ = RunElapsedTimerAsync(_timer.Token);
        await RefreshAsync();
    }

    public void OnNavigatedFrom() => Dispose();

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
        _coordinator?.Dispose();
        _coordinator = null;
    }

    public async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            // Phase 17 (RT-003): not dropped; the running refresh does one more pass when it finishes.
            Interlocked.Exchange(ref _dirty, 1);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _dirty, 0);
                await RefreshOnceAsync();
            }
            while (Interlocked.Exchange(ref _dirty, 0) == 1);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(HasMyTables));
            OnPropertyChanged(nameof(HasNoMyTables));
        }
    }

    // Phase 17 (RT-003): events, reconnects and safety ticks ask here; a burst becomes one coalesced, single-flight reload.
    private void RequestRefresh()
    {
        _coordinator ??= new RefreshCoordinator(RefreshAsync);
        _ = _coordinator.Request();
    }

    private async Task RefreshOnceAsync()
    {
        await ExecuteAsync(async () =>
        {
            if (IsMyTablesMode)
            {
                await RefreshMyTablesAsync();
            }

            if (IsOverviewMode)
            {
                await Overview.RefreshAsync();
            }

            var result = await _floorApi.GetMapAsync();
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.IsConnectionFailure
                    ? "Connection unavailable. The map will refresh when the server is back."
                    : result.Message;
                return;
            }

            ApplyMap(result.Data);

            // Phase 17 (RT-007): the order open beside the map is read again with it (reconnect, gap, safety tick).
            if (Details.Order is not null)
            {
                await Details.ReloadOrderAsync();
            }
        });
    }

    public async Task RefreshMyTablesAsync()
    {
        var result = await _floorApi.GetMyTablesAsync();
        if (result is not { Success: true, Data: { } overview })
        {
            return;
        }

        MyTables.Clear();
        foreach (var t in overview.Tables)
        {
            MyTables.Add(HotelPOS.Desktop.Modules.Dashboard.MyTableRow.From(t));
        }

        MyTablesSummary = overview.TableCount == 0
            ? "No active tables assigned to you."
            : $"{Plural.Count(overview.TableCount, "table")} · {Plural.Count(overview.TotalGuestCount, "guest")} · {Plural.Count(overview.ActiveOrderCount, "active order")} · {HotelPOS.Desktop.Modules.Billing.Money.Format(overview.TotalOrderAmount)}";
        OnPropertyChanged(nameof(HasMyTables));
        OnPropertyChanged(nameof(HasNoMyTables));
    }

    [RelayCommand]
    private async Task OpenMyTableAsync(HotelPOS.Desktop.Modules.Dashboard.MyTableRow? row)
    {
        if (row is null)
        {
            return;
        }

        await OpenFromOverviewAsync(row.TableId);
    }

    private Task OpenFromOverviewAsync(int tableId)
    {
        ViewMode = _preferences?.TableMapMode == ListMode ? ListMode : MapMode;
        if (_tiles.TryGetValue(tableId, out var tile))
        {
            SelectedTable = tile;
        }
        else
        {
            _selectAfterLoad = tableId;
            return RefreshAsync();
        }

        return Task.CompletedTask;
    }

    private void RefreshActiveSecondaryViews()
    {
        if (IsMyTablesMode)
        {
            _ = RefreshMyTablesAsync();
        }
        else if (IsOverviewMode)
        {
            _ = Overview.RefreshAsync();
        }
    }

    private sealed record RealtimeNotice;

    public void ApplyMap(TableMapDto map)
    {
        _serverClockOffset = map.ServerTimeUtc - DateTime.UtcNow;
        var selectedId = SelectedTable?.Id;

        var seen = new HashSet<int>();
        Sections.Clear();
        foreach (var section in map.Sections)
        {
            var sectionVm = new TableMapSectionViewModel(section.Id, section.Name);
            foreach (var table in section.Tables)
            {
                seen.Add(table.Id);
                if (_tiles.TryGetValue(table.Id, out var tile))
                {
                    if (tile.StateTimestampUtc <= map.ServerTimeUtc)
                    {
                        tile.Apply(table, map.ServerTimeUtc);
                    }
                }
                else
                {
                    tile = new TableTileViewModel(table, map.ServerTimeUtc);
                    _tiles[table.Id] = tile;
                }

                tile.UpdateElapsed(ServerNowUtc);
                sectionVm.Tables.Add(tile);
            }

            sectionVm.Refresh(IsMapMode);
            Sections.Add(sectionVm);
        }

        foreach (var removed in _tiles.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _tiles.Remove(removed);
        }

        RebuildFilters();
        var select = _selectAfterLoad ?? selectedId;
        _selectAfterLoad = null;
        SelectedTable = select is { } id && _tiles.TryGetValue(id, out var keep) ? keep : null;
        UpdateSummary();
    }

    public void ApplyTable(TableDto table)
    {
        if (_tiles.TryGetValue(table.Id, out var tile))
        {
            tile.Apply(table, tile.StateTimestampUtc);
            tile.UpdateElapsed(ServerNowUtc);
            UpdateSummary();
            Details.OnTableChanged();
        }
    }

    partial void OnSelectedFilterChanged(SectionFilter? value)
    {
        foreach (var section in Sections)
        {
            section.IsVisible = value?.SectionId is null || value.SectionId == section.Id;
        }
    }

    partial void OnSelectedTableChanged(TableTileViewModel? oldValue, TableTileViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }

        Details.Show(newValue);
    }

    [RelayCommand]
    private void SelectTable(TableTileViewModel? table) => SelectedTable = table;

    // Dine-in order from anywhere on the map: pick a free table, and the table panel opens with its New order button.
    [ObservableProperty]
    private bool _isPickerOpen;

    public ObservableCollection<TableTileViewModel> FreeTables { get; } = new();

    public bool HasNoFreeTables => FreeTables.Count == 0;

    [RelayCommand]
    private void NewDineInOrder()
    {
        FreeTables.Clear();
        foreach (var tile in _tiles.Values.Where(t => t.IsAvailable && !t.IsMerged).OrderBy(t => t.SectionName).ThenBy(t => t.Code, StringComparer.OrdinalIgnoreCase))
        {
            FreeTables.Add(tile);
        }

        OnPropertyChanged(nameof(HasNoFreeTables));
        IsPickerOpen = !IsPickerOpen;
    }

    [RelayCommand]
    private void PickFreeTable(TableTileViewModel? table)
    {
        IsPickerOpen = false;
        if (table is not null)
        {
            SelectedTable = table;
        }
    }

    [RelayCommand]
    private Task RefreshMapAsync() => RefreshAsync();

    private void OnTableStatusChanged(TableStatusChangedEvent change)
    {
        if (!_tiles.TryGetValue(change.TableId, out var tile))
        {
            // A table this map does not know (just created or reactivated): reload everything.
            RequestRefresh();
            return;
        }

        if (tile.Apply(change))
        {
            tile.UpdateElapsed(ServerNowUtc);
            UpdateSummary();
            Details.OnTableChanged();
            if (tile.NeedsIdentity)
            {
                _ = LoadIdentityAsync(tile);
            }
        }

        RefreshActiveSecondaryViews();
    }

    // A chair changed (seated, paid, left, cleaned): the tile's "3/4 seated" and the open table's chair chips follow it at once.
    private void OnChairStatusChanged(ChairStatusChangedEvent change)
    {
        if (_tiles.TryGetValue(change.TableId, out var tile) && tile.Apply(change))
        {
            Details.OnTableChanged();
        }
    }

    // The table event carries no order identity (FLR-025): read the table once to learn its groups, then let the details follow.
    private async Task LoadIdentityAsync(TableTileViewModel tile)
    {
        try
        {
            var result = await _floorApi.GetTableAsync(tile.Id);
            if (result is { Success: true, Data: { } detail } && tile.NeedsIdentity)
            {
                tile.ApplyIdentity(detail.Table);
                Details.OnTableChanged();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The next map refresh fills it in.
        }
    }

    private void OnOrderChanged(int orderId)
    {
        if (Details.Order?.Id == orderId)
        {
            _ = Details.ReloadOrderAsync();
        }

        // The tile shows the order's running total: reload the map when an order's items change.
        if (_tiles.Values.Any(t => t.CurrentOrderId == orderId))
        {
            RequestRefresh();
            return;
        }

        RefreshActiveSecondaryViews();
    }

    private void RebuildFilters()
    {
        var selectedId = SelectedFilter?.SectionId;
        Filters.Clear();
        Filters.Add(new SectionFilter(null, "All"));
        foreach (var section in Sections)
        {
            Filters.Add(new SectionFilter(section.Id, section.Name));
        }

        SelectedFilter = Filters.FirstOrDefault(f => f.SectionId == selectedId) ?? Filters[0];
        OnSelectedFilterChanged(SelectedFilter);
    }

    private void UpdateSummary()
    {
        var available = _tiles.Values.Count(t => t.Status == TableStatus.Available);
        var inUse = _tiles.Values.Count(t => t.Status is not (TableStatus.Available or TableStatus.OutOfService));
        SummaryText = $"{available} available · {inUse} in use · {_tiles.Count} tables";
    }

    private async Task RunElapsedTimerAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        var ticks = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                ticks++;
                if (ticks % 2 == 0)
                {
                    var now = ServerNowUtc;
                    foreach (var tile in _tiles.Values)
                    {
                        tile.UpdateElapsed(now);
                    }
                }

                // Phase 17 (RT-003/RT-005 for the map): safety reload to repair what a lost event left behind, every 60 s
                // while the hub is up and every 15 s while it is down but the server may still answer over HTTP.
                if (_realtime.Status != ConnectionStatus.Connected || ticks % 4 == 0)
                {
                    RequestRefresh();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Page closed.
        }
    }
}
