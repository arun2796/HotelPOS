using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Devices;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Reports;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Controls;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Dashboard;

// The Phase 20 tile shape, still used by the cashier home (Modules/Cash); the admin dashboard moved to KpiCard below.
public sealed record KpiTile(string Title, string Value, string Detail, string Glyph, string? Module = null)
{
    // The tile list's automation name: "Pending bills: 0, nothing waiting" rather than the record dump.
    public override string ToString() => $"{Title}: {Value}, {Detail}";
}

// One KPI card (Phase 21 A2): icon + tone, the figure, a caption, an optional change versus yesterday (only when the
// data is real) and an optional progress (occupancy). Module/Parameter is where a click goes (a report key, a module).
public sealed record KpiCard(string Title, string Value, string Detail, string Icon, StatusTone Tone,
    string? Module = null, object? Parameter = null, double? Delta = null, double? Progress = null)
{
    public bool HasProgress => Progress is not null;

    /// <summary>For the bar binding (a nullable would be a binding error on a double); 0 when the card has no progress.</summary>
    public double ProgressValue => Progress ?? 0;
}

// Share: the item's amount relative to the best seller (0..1), drawn as a bar. ImageFile: the cached picture (D11), else initials.
public sealed record TopItemRow(int Rank, string Name, string Quantity, string Amount, double Share = 0, string? ImageFile = null)
{
    public string Initials => Dashboard.Initials.Of(Name);
}

// Manager panels (Phase 20.6): kitchen performance per station, waiters today, terminals online/offline.
public sealed record KitchenStationRow(string Station, string Tickets, string AveragePrep, string LatePercent, bool HasLate);

public sealed record StaffRow(string Name, string Orders, string Sales)
{
    public string Initials => Dashboard.Initials.Of(Name);
}

// Phase 22 P4: one user on the Staff today card. Status is built from live connection, open shift and active orders.
public sealed record DutyRow(string Name, string Role, string Status, bool IsOnline)
{
    public string Initials => Dashboard.Initials.Of(Name);

    public StatusDisplay Display => IsOnline ? new StatusDisplay("Online", StatusTone.Success, "signal") : new StatusDisplay("Not connected", StatusTone.Neutral, "wifi-off");
}

public sealed record DeviceRow(string Name, string Kind, string Status, bool IsOnline)
{
    public StatusDisplay Display => IsOnline ? new StatusDisplay("Online", StatusTone.Success, "signal") : new StatusDisplay("Offline", StatusTone.Danger, "wifi-off");
}

public sealed record DayBar(string Label, string Amount, double Height, bool IsToday, string CompactAmount = "");

public sealed record HourBar(string Label, string Amount, double Height, bool IsPeak, string CompactAmount = "");

// One payment method in today's split: ColorIndex picks the chart colour (Brush.Chart.N).
public sealed record ChartSlice(string Label, string AmountText, string PercentText, int ColorIndex, Geometry Shape);

// One status in the Live Order Status donut (A3): the badge for the legend, how many orders, the share and the ring segment.
public sealed record StatusSlice(StatusDisplay Display, int Count, string PercentText, int ColorIndex, Geometry Shape)
{
    public string CountText => Count.ToString(CultureInfo.CurrentCulture);
}

// Manager command centre: one live operational figure (tables, kitchen, pickups, bills, shifts) as a compact tile; Tone flags attention.
public sealed record OpsItem(string Label, string Value, string Detail, string Icon, StatusTone Tone, string? Module = null)
{
    public string DotBrushKey => StatusLabels.SolidBrushKey(Tone);
}

// Table status summary (A5): one count per table status that occurs on the floor.
public sealed record TableStatusCount(StatusDisplay Display, int Count)
{
    public string CountText => Count.ToString(CultureInfo.CurrentCulture);
}

// Recent activity (A6): an audit-log row or a live notice as one readable line.
public sealed record ActivityRow(string TimeText, string Text, StatusTone Tone, bool IsLive)
{
    public string DotBrushKey => StatusLabels.SolidBrushKey(Tone);
}

/// <summary>Phase 7 (WT2): one open customer group of the signed-in waiter on the desktop waiter home.</summary>
public sealed record WaiterGroupRow(
    int OrderId,
    int OrderNumber,
    int? TableId,
    string TableCode,
    int GuestCount,
    string Label,
    StatusDisplay StatusDisplay,
    OrderStatus Status,
    string AmountText,
    string ItemsText)
{
    // Items can be added until the bill is asked for; later states open the table page (withdraw bill, supplemental).
    public bool CanContinue => TableId is not null
        && Status is OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing or OrderStatus.Ready or OrderStatus.Served;

    public bool IsPaymentPending => Status is OrderStatus.BillRequested or OrderStatus.Billed;

    public string PaymentText => IsPaymentPending ? "Payment pending" : string.Empty;

    public static WaiterGroupRow From(OrderSummaryDto dto) => new(
        dto.Id,
        dto.OrderNumber,
        dto.TableId,
        dto.TableCode,
        dto.GuestCount,
        !string.IsNullOrWhiteSpace(dto.SeatingLabel) ? dto.SeatingLabel!
            : string.IsNullOrWhiteSpace(dto.TableCode) ? $"Order #{dto.OrderNumber}" : $"{dto.TableCode} · Order #{dto.OrderNumber}",
        StatusPresentation.For(dto.Status),
        dto.Status,
        Rupees.Format(dto.ApproxTotal),
        Plural.Count(dto.ItemCount, "item"));
}

/// <summary>Phase 7 (WT2): a free table offered on the waiter home.</summary>
public sealed record WaiterFreeTableRow(int TableId, string Code, string SectionName, string CapacityText)
{
    public static WaiterFreeTableRow From(WaiterAvailableTableDto dto) => new(dto.Id, dto.Code, dto.SectionName, Plural.Count(dto.Capacity, "seat"));
}

/// <summary>Phase 7 (WT4): one Ready kitchen ticket of the signed-in waiter; Confirm pickup acts on this ticket only.</summary>
public sealed record WaiterTicketRow(int TicketId, string TicketNumber, string Label, string ItemSummary, string ReadyText)
{
    public static WaiterTicketRow From(WaiterTicketDto dto) => new(
        dto.Id,
        dto.TicketNumber,
        (string.IsNullOrWhiteSpace(dto.TableCode) ? $"Order #{dto.OrderNumber}" : dto.TableCode + (string.IsNullOrWhiteSpace(dto.BillLetter) ? string.Empty : $" · Bill {dto.BillLetter}")) + " · " + dto.TicketNumber,
        dto.ItemSummary,
        dto.ReadyAtUtc is { } ready ? "Ready " + ready.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) : "Ready");
}

/// <summary>Phase 7 gap (pending-KOT list): one ticket of the signed-in waiter that is still with the kitchen; the row opens its table.</summary>
public sealed record WaiterPendingRow(int TicketId, int? TableId, string Label, string ItemSummary, string StatusText)
{
    public bool CanOpenTable => TableId is not null;

    public static WaiterPendingRow From(WaiterTicketDto dto, DateTime nowUtc)
    {
        var minutes = Math.Max(0, (int)(nowUtc - dto.CreatedAtUtc).TotalMinutes);
        var state = dto.Status switch
        {
            KitchenOrderStatus.New => "Sent",
            KitchenOrderStatus.Accepted => "Accepted",
            KitchenOrderStatus.Preparing => "Cooking",
            _ => dto.Status.ToString(),
        };
        return new WaiterPendingRow(
            dto.Id,
            dto.TableId,
            (string.IsNullOrWhiteSpace(dto.TableCode) ? $"Order #{dto.OrderNumber}" : dto.TableCode + (string.IsNullOrWhiteSpace(dto.BillLetter) ? string.Empty : $" · Bill {dto.BillLetter}")) + " · " + dto.TicketNumber,
            dto.ItemSummary,
            $"{state} · {minutes} min");
    }
}

/// <summary>Phase 7 gap (pickup history): a ticket this waiter picked up today, with how it left the pass.</summary>
public sealed record WaiterPickedRow(string Label, string ItemSummary, string PickedText)
{
    public static WaiterPickedRow From(KitchenTicketDto ticket) => new(
        (string.IsNullOrWhiteSpace(ticket.TableCode) ? $"Order #{ticket.OrderNumber}" : ticket.TableCode) + " · " + ticket.TicketNumber,
        string.Join(", ", ticket.Items.Where(i => !i.IsCancelled).Select(i => $"{i.Quantity} × {i.Name}")),
        (ticket.CompletedAtUtc is { } at ? at.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) + " · " : string.Empty) + Kitchen.CompletedTicketRow.PickupKindText(ticket.PickupKind));
}

/// <summary>HPOS-F001: One waiter-owned active table row for Desktop Dashboard and Tables -> My Tables.</summary>
public sealed record MyTableRow(
    int TableId,
    string TableLabel,
    string SectionName,
    int GuestCount,
    int ActiveOrderCount,
    StatusDisplay OrderDisplay,
    int ReadyItemCount,
    string BillRequestStatus,
    bool HasBillRequested,
    string LastActivityText,
    string AmountText,
    string NoteText)
{
    public string GuestsText => Plural.Count(GuestCount, "guest");
    public string OrdersText => Plural.Count(ActiveOrderCount, "active order");
    public string ReadyText => ReadyItemCount > 0 ? $"{ReadyItemCount} ready" : "—";
    public bool HasReadyItems => ReadyItemCount > 0;
    public bool HasNote => NoteText.Length > 0;

    public static MyTableRow From(MyTableDto dto) => new(
        dto.TableId,
        dto.DisplayTableLabel,
        dto.SectionName,
        dto.GuestCount,
        dto.ActiveOrderCount,
        StatusPresentation.For(dto.PrimaryOrderStatus),
        dto.ReadyItemCount,
        dto.BillRequestStatus,
        dto.HasBillRequested,
        dto.LastActivityUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture),
        dto.OrderAmount is { } amt ? Rupees.Format(amt) : "—",
        dto.HasOtherWaiterOrders ? $"+{Plural.Count(dto.OtherWaiterOrderCount, "other waiter order")}" : string.Empty);
}

internal static class Initials
{
    public static string Of(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => char.IsLetterOrDigit(p[0])).ToList();
        return parts.Count switch
        {
            0 => "?",
            1 => parts[0].Length > 1 ? parts[0][..2].ToUpperInvariant() : parts[0].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[1][..1]).ToUpperInvariant(),
        };
    }
}

public sealed partial class DashboardViewModel : ViewModelBase, INavigationAware, ISafetyPolled, IDisposable
{
    public const int OrdersPageSize = 10;
    public const int MaxTableCards = 8;
    public const int MaxActivity = 8;
    private const int ChartColours = 6;

    private static readonly string[] RefreshEvents =
    {
        HubEvents.PaymentCompleted, HubEvents.OrderCreated, HubEvents.OrderUpdated, HubEvents.OrderCancelled, HubEvents.OrderReady,
        HubEvents.OrderServed, HubEvents.BillRequested, HubEvents.KitchenTicketUpdated, HubEvents.TableStatusChanged, HubEvents.DeviceStatusChanged,
    };

    private readonly IReportsApi _api;
    private readonly IDevicesApi _devices;
    private readonly IOrdersApi _orders;
    private readonly IFloorApi _floor;
    private readonly IAuditApi _audit;
    private readonly NoticeCenter _notices;
    private readonly IMenuCache _menuCache;
    private readonly IRealtimeClient _realtime;
    private readonly INavigationService _navigation;
    private readonly List<IDisposable> _subscriptions = new();
    private List<OrderSummaryDto> _activeOrders = new();
    private CancellationTokenSource? _debounce;
    private CancellationTokenSource? _timer;
    private bool _rebuildingOrders;
    private bool _listening;

    private readonly IKitchenApi? _kitchen;
    private readonly string? _userName;

    public DashboardViewModel(
        IReportsApi api,
        IRealtimeClient realtime,
        IAuthSession session,
        INavigationService navigation,
        IDevicesApi devices,
        IOrdersApi orders,
        IFloorApi floor,
        IAuditApi audit,
        NoticeCenter notices,
        IMenuCache menuCache,
        ILocalDraftStore? drafts = null,
        IKitchenApi? kitchen = null)
    {
        _kitchen = kitchen;
        _userName = session.User?.DisplayName;
        _api = api;
        _realtime = realtime;
        _navigation = navigation;
        _devices = devices;
        _orders = orders;
        _floor = floor;
        _audit = audit;
        _notices = notices;
        _menuCache = menuCache;
        var user = session.User;
        // Phase 7 (WT2): unsent orders kept on this terminal, next to the held and free-table lists of the waiter home.
        Drafts = drafts is null ? null : new DraftListViewModel(drafts, orders, navigation, session.User?.Id ?? 0);
        IsManagerView = user?.Permissions.Contains(Permissions.ReportsView) ?? false;
        // The Orders screen (ModuleRegistry.Orders) is for administrators and managers.
        _canOpenOrdersScreen = user?.Roles.Any(r => r is Roles.Admin or Roles.Manager) ?? false;
        // api/admin/devices is administrator-only, so a manager sees the kitchen and staff panels but not the devices one.
        ShowDevices = user?.Permissions.Contains(Permissions.DevicesManage) ?? false;
        // D10: the audit log needs AuditView; without it Recent activity falls back to this session's bell feed.
        HasAuditAccess = user?.Permissions.Contains(Permissions.AuditView) ?? false;
        WelcomeText = string.IsNullOrWhiteSpace(user?.DisplayName) ? "Welcome back" : $"Welcome back, {user!.DisplayName}";
        OrderFilters.Add(new OrderStatusFilter(null, "All", 0));
        _selectedOrderFilter = OrderFilters[0];
        _connectionDisplay = ConnectionDisplayFor(realtime.Status);
    }

    public bool IsManagerView { get; }

    public bool IsWaiterView => !IsManagerView;

    public bool ShowDevices { get; }

    public bool HasAuditAccess { get; }

    public string WelcomeText { get; }

    // ----- Header (A2)

    [ObservableProperty]
    private StatusDisplay _connectionDisplay;

    [ObservableProperty]
    private string _updatedText = string.Empty;

    [ObservableProperty]
    private string _businessDayText = string.Empty;

    [ObservableProperty]
    private int _reservationsToday;

    // ----- KPI cards (A2)

    public ObservableCollection<KpiCard> Cards { get; } = new();

    // ----- Live order status (A3) and the active orders table (A4)

    public ObservableCollection<StatusSlice> OrderStatusSlices { get; } = new();

    /// <summary>Manager command centre: live operations from data the dashboard already loads (no extra endpoint).</summary>
    public ObservableCollection<OpsItem> Operations { get; } = new();

    public bool HasOperations => Operations.Count > 0;

    private DashboardDto? _lastDashboard;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveOrders))]
    private int _activeOrderCount;

    public bool HasActiveOrders => ActiveOrderCount > 0;

    public ObservableCollection<OrderStatusFilter> OrderFilters { get; } = new();

    public IReadOnlyList<SortOption> OrderSortOptions => ActiveOrderQueries.SortOptions;

    public ObservableCollection<OrderRow> ActiveOrderRows { get; } = new();

    [ObservableProperty]
    private OrderStatusFilter? _selectedOrderFilter;

    [ObservableProperty]
    private string _orderSearch = string.Empty;

    [ObservableProperty]
    private SortOption _selectedOrderSort = ActiveOrderQueries.SortOptions[0];

    [ObservableProperty]
    private int _orderPageIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilteredOrders))]
    private int _filteredOrderCount;

    public bool HasFilteredOrders => FilteredOrderCount > 0;

    [ObservableProperty]
    private string? _ordersError;

    // ----- Table status (A5)

    public ObservableCollection<TableTileViewModel> TableTiles { get; } = new();

    public ObservableCollection<TableStatusCount> TableStatusCounts { get; } = new();

    [ObservableProperty]
    private string _moreTablesText = string.Empty;

    [ObservableProperty]
    private string _tablesSummary = string.Empty;

    public bool HasTables => TableTiles.Count > 0;

    // ----- Recent activity (A6)

    public ObservableCollection<ActivityRow> Activity { get; } = new();

    public bool HasActivity => Activity.Count > 0;

    public string ActivitySourceText => HasAuditAccess ? "From the audit log, live events on top." : "Live events of this session (the audit log needs the Audit permission).";

    // ----- Phase 20.6 panels, kept: kitchen performance, staff today, terminals

    public ObservableCollection<KitchenStationRow> KitchenStations { get; } = new();

    public ObservableCollection<StaffRow> Staff { get; } = new();

    // Phase 22 P4: live connections + open shifts + active orders from DashboardDto.StaffOnDuty (presence, not attendance).
    public ObservableCollection<DutyRow> OnDuty { get; } = new();

    public ObservableCollection<DeviceRow> Devices { get; } = new();

    public ObservableCollection<MyTableRow> MyTables { get; } = new();

    [ObservableProperty]
    private string _myTablesSummary = "No active tables assigned to you.";

    public bool HasMyTables => MyTables.Count > 0;

    // Phase 7 (WT2): the waiter home lists beside My Tables (GET api/waiter/home).
    public ObservableCollection<WaiterGroupRow> MyGroups { get; } = new();

    public ObservableCollection<WaiterTicketRow> ReadyTickets { get; } = new();

    public ObservableCollection<WaiterPendingRow> PendingTickets { get; } = new();

    public ObservableCollection<WaiterPickedRow> PickedTickets { get; } = new();

    public bool HasPendingTickets => PendingTickets.Count > 0;

    public bool HasPickedTickets => PickedTickets.Count > 0;

    public ObservableCollection<WaiterGroupRow> HeldGroups { get; } = new();

    [ObservableProperty]
    private string _waiterHomeSummary = string.Empty;

    public bool HasMyGroups => MyGroups.Count > 0;

    public bool HasReadyTickets => ReadyTickets.Count > 0;

    public bool HasHeldGroups => HeldGroups.Count > 0;

    // Phase 14 (Phase 7 gaps): free tables and unsent drafts on the waiter home.
    public ObservableCollection<WaiterFreeTableRow> AvailableTables { get; } = new();

    public bool HasAvailableTables => AvailableTables.Count > 0;

    public DraftListViewModel? Drafts { get; }

    private readonly Dictionary<int, OrderSummaryDto> _heldById = new();

    [ObservableProperty]
    private string _kitchenAveragePrep = "—";

    [ObservableProperty]
    private string _kitchenLatePercent = "—";

    [ObservableProperty]
    private string _devicesSummary = string.Empty;

    // The card lists at most MaxDevicesShown terminals (online ones first); the rest is one line, not a long scroll.
    public const int MaxDevicesShown = 6;

    [ObservableProperty]
    private string _moreDevicesText = string.Empty;

    public bool HasKitchen => KitchenStations.Count > 0;

    public bool HasStaff => Staff.Count > 0;

    public bool HasOnDuty => OnDuty.Count > 0;

    public bool HasDevices => Devices.Count > 0;

    // ----- Charts kept from Phase 20: 7-day bars, payments donut, top items (now with thumbnails, D11)

    public ObservableCollection<TopItemRow> TopItems { get; } = new();

    public ObservableCollection<DayBar> DayBars { get; } = new();

    public ObservableCollection<HourBar> HourlyBars { get; } = new();

    [ObservableProperty]
    private string _peakHourText = string.Empty;

    public ObservableCollection<ChartSlice> PaymentSlices { get; } = new();

    [ObservableProperty]
    private string _paymentTotal = string.Empty;

    public bool HasPayments => PaymentSlices.Count > 0;

    public bool HasTopItems => TopItems.Count > 0;

    public int RefreshCount { get; private set; }

    // Events arrive in bursts (one payment fires three of them); the dashboard reloads once, a moment later.
    internal TimeSpan DebounceDelay { get; set; } = TimeSpan.FromSeconds(5);

    public async Task OnNavigatedToAsync(object? parameter)
    {
        foreach (var eventName in RefreshEvents)
        {
            _subscriptions.Add(_realtime.Subscribe<object>(eventName, notice => ScheduleRefresh()));
        }

        _realtime.StatusChanged += OnConnectionChanged;
        if (!_listening)
        {
            _notices.Items.CollectionChanged += OnNoticesChanged;
            _listening = true;
        }

        await RefreshAsync();
        _timer = new CancellationTokenSource();
        _ = RunTimerAsync(_timer.Token);
    }

    public void OnNavigatedFrom() => Dispose();

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _realtime.StatusChanged -= OnConnectionChanged;
        if (_listening)
        {
            _notices.Items.CollectionChanged -= OnNoticesChanged;
            _listening = false;
        }

        _debounce?.Cancel();
        _debounce?.Dispose();
        _debounce = null;
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
    }

    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            if (IsManagerView)
            {
                await LoadManagerAsync();
            }
            else
            {
                await LoadMineAsync();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void ScheduleRefresh()
    {
        _debounce?.Cancel();
        _debounce?.Dispose();
        var source = new CancellationTokenSource();
        _debounce = source;
        _ = DelayedRefreshAsync(source.Token);
    }

    // ----- Derivations (pure, tested)

    /// <summary>Percent change of today against yesterday; null when yesterday is unknown or zero (no invented comparison).</summary>
    public static double? SalesDelta(decimal today, decimal? yesterday) =>
        yesterday is { } y && y > 0 ? (double)((today - y) / y * 100) : null;

    /// <summary>Sales ÷ settled bills; null until a bill is settled.</summary>
    public static decimal? AverageOrderValue(decimal sales, int bills) => bills > 0 ? sales / bills : null;

    public static double Occupancy(int active, int total) => total <= 0 ? 0 : Math.Clamp((double)active / total, 0, 1);

    public static StatusDisplay ConnectionDisplayFor(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Connected => new StatusDisplay("Online", StatusTone.Success, "signal"),
        ConnectionStatus.Connecting or ConnectionStatus.Reconnecting => StatusPresentation.Reconnecting,
        _ => StatusPresentation.Offline,
    };

    // ----- Commands

    [RelayCommand]
    private Task RefreshNowAsync() => RefreshAsync();

    [RelayCommand]
    private Task OpenAsync(KpiCard? card) => card?.Module is { } module ? _navigation.NavigateToAsync(module, card.Parameter) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenAuditAsync() => _navigation.NavigateToAsync(ModuleRegistry.Audit);

    [RelayCommand]
    private Task OpenOrdersAsync() => _navigation.NavigateToAsync(ModuleRegistry.Orders);

    [RelayCommand]
    private Task OpenFloorPlanAsync() => _navigation.NavigateToAsync(ModuleRegistry.Tables);

    private readonly bool _canOpenOrdersScreen;

    /// <summary>UAT-05: "View" on an order row reaches that order by its id: a dine-in order on its table, a takeaway or delivery on the Orders
    /// screen (or in the builder for staff without it). It used to open Tables with a null table id for an order that has no table.</summary>
    [RelayCommand]
    private Task ViewOrderAsync(OrderRow? row) => row is null ? Task.CompletedTask : OrderNavigation.ViewAsync(_navigation, row.Order, _canOpenOrdersScreen);

    [RelayCommand]
    private Task OpenTableAsync(TableTileViewModel? tile) => tile is null ? Task.CompletedTask : _navigation.NavigateToAsync(ModuleRegistry.Tables, tile.Id);

    [RelayCommand]
    private Task OpenMyTableAsync(MyTableRow? row) => row is null ? Task.CompletedTask : _navigation.NavigateToAsync(ModuleRegistry.Tables, row.TableId);

    // Continue order: the builder opens the group's table, bill and chairs already fixed (nothing is asked again).
    [RelayCommand]
    private Task ContinueGroupAsync(WaiterGroupRow? row)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        return row.TableId is { } tableId && row.CanContinue
            ? _navigation.NavigateToPageAsync<OrderBuilderViewModel>(new OrderBuilderContext(tableId, row.TableCode, OrderBuilderMode.AppendItems, row.GuestCount, row.OrderId, row.OrderNumber))
            : row.TableId is { } openTableId ? _navigation.NavigateToAsync(ModuleRegistry.Tables, openTableId) : _navigation.NavigateToAsync(ModuleRegistry.Orders);
    }

    // Held order (a kept draft): resume it in the builder.
    [RelayCommand]
    private Task ResumeHeldAsync(WaiterGroupRow? row)
    {
        if (row is null || !_heldById.TryGetValue(row.OrderId, out var held))
        {
            return Task.CompletedTask;
        }

        return _navigation.NavigateToPageAsync<OrderBuilderViewModel>(new OrderBuilderContext(
            held.TableId, held.TableCode, OrderBuilderMode.EditDraft, held.GuestCount, held.Id, held.OrderNumber, held.OrderType));
    }

    // A free table: open it on the floor map (seat guests, start an order).
    [RelayCommand]
    private Task OpenFreeTableAsync(WaiterFreeTableRow? row) =>
        row is null ? Task.CompletedTask : _navigation.NavigateToAsync(ModuleRegistry.Tables, row.TableId);

    // A ticket still with the kitchen: its table page holds Make fewer, Change note and Cancel (with approval once the dish is cooking).
    [RelayCommand]
    private Task OpenPendingTicketAsync(WaiterPendingRow? row) =>
        row?.TableId is { } tableId ? _navigation.NavigateToAsync(ModuleRegistry.Tables, tableId) : Task.CompletedTask;

    // Acts on exactly this ticket; the server refuses one that is not Ready.
    [RelayCommand]
    private async Task ConfirmTicketPickupAsync(WaiterTicketRow? row)
    {
        if (row is null)
        {
            return;
        }

        var result = await _orders.ConfirmTicketPickupAsync(row.TicketId);
        // The refresh clears ErrorMessage, so a refusal is set after it (it used to vanish before anyone could read it).
        var failure = result.Success ? null : ApiFailures.Describe(result);
        await RefreshAsync();
        ErrorMessage = failure;
    }

    [RelayCommand]
    private Task OpenAllMyTablesAsync() => _navigation.NavigateToAsync(ModuleRegistry.Tables, TableMapViewModel.MyTablesMode);

    [RelayCommand]
    private Task OpenReportAsync(string? key) => _navigation.NavigateToAsync(ModuleRegistry.Reports, key);

    [RelayCommand]
    private void OrderPageChanged(int pageIndex) => ApplyOrderFilters();

    // ----- Loading

    private async Task DelayedRefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(DebounceDelay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await RefreshAsync();
    }

    private async Task LoadManagerAsync()
    {
        var result = await _api.GetDashboardAsync();
        if (!result.Success || result.Data is null)
        {
            ErrorMessage = result.IsConnectionFailure ? "Connection unavailable. Figures will refresh when the server is back." : result.Message;
            return;
        }

        var d = result.Data;
        ErrorMessage = null;
        RefreshCount++;
        _lastDashboard = d;
        ReservationsToday = d.ReservationsToday;
        BusinessDayText = "Business day " + d.BusinessDay.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        UpdatedText = "Updated " + d.GeneratedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        Replace(Cards, BuildCards(d));
        BuildOperations();
        var best = d.TopItems.Count == 0 ? 0m : d.TopItems.Max(t => t.Amount);
        Replace(TopItems, d.TopItems.Select((t, i) => new TopItemRow(i + 1, t.ItemName, t.Quantity.ToString(CultureInfo.CurrentCulture),
            Rupees.Format(t.Amount), best == 0 ? 0 : (double)(t.Amount / best))));
        var max = d.LastDays.Count == 0 ? 0m : d.LastDays.Max(p => p.NetSales);
        Replace(DayBars, d.LastDays.Select(p => new DayBar(
            p.Day.ToString("ddd", CultureInfo.CurrentCulture),
            Rupees.Format(p.NetSales),
            max == 0 ? 0 : (double)(p.NetSales / max),
            p.Day == d.BusinessDay,
            p.NetSales == 0 ? string.Empty : Money.Compact(p.NetSales))));
        var maxHourly = d.HourlyToday.Count == 0 ? 0m : d.HourlyToday.Max(h => h.NetSales);
        var peakPoint = maxHourly > 0 ? d.HourlyToday.FirstOrDefault(h => h.NetSales == maxHourly) : null;
        PeakHourText = peakPoint is not null ? $"Peak: {peakPoint.Label} ({Rupees.Format(peakPoint.NetSales)})" : string.Empty;
        Replace(HourlyBars, d.HourlyToday.Select(h => new HourBar(
            h.Hour switch { 0 => "12a", 12 => "12p", < 12 => $"{h.Hour}a", _ => $"{h.Hour - 12}p" },
            Rupees.Format(h.NetSales),
            maxHourly == 0 ? 0 : (double)(h.NetSales / maxHourly),
            maxHourly > 0 && h.NetSales == maxHourly,
            h.NetSales == 0 ? string.Empty : Money.Compact(h.NetSales))));
        OnPropertyChanged(nameof(HasTopItems));
        Replace(OnDuty, d.StaffOnDuty.Select(BuildDutyRow));
        OnPropertyChanged(nameof(HasOnDuty));

        // Each panel below is optional: the dashboard stays intact when one endpoint is unavailable.
        await LoadActiveOrdersAsync();
        await LoadTablesAsync();
        await LoadActivityAsync();
        await LoadPaymentSplitAsync(d.BusinessDay);
        await LoadKitchenAsync(d.BusinessDay);
        await LoadStaffAsync(d.BusinessDay);
        await LoadDevicesAsync();
        await LoadThumbnailsAsync();
    }

    /// <summary>The four cards (A2): sales with a real delta only when yesterday's figure exists, orders, derived AOV, occupancy.</summary>
    public static IReadOnlyList<KpiCard> BuildCards(DashboardDto d)
    {
        var yesterday = d.LastDays.FirstOrDefault(p => p.Day == d.BusinessDay.AddDays(-1))?.NetSales;
        var delta = SalesDelta(d.TodaySales, yesterday);
        var salesDetail = delta is null
            ? Plural.Count(d.BillsToday, "bill") + " settled"
            : $"vs {Rupees.Format(yesterday!.Value)} yesterday";
        var aov = AverageOrderValue(d.TodaySales, d.BillsToday);
        var occupancy = Occupancy(d.ActiveTables, d.TotalTables);
        return new[]
        {
            new KpiCard("Today's sales", Rupees.Format(d.TodaySales), salesDetail, "receipt", StatusTone.Success,
                ModuleRegistry.Reports, ReportKeys.DailySales, delta),
            new KpiCard("Orders today", d.OrdersToday.ToString(CultureInfo.CurrentCulture), $"{d.OpenOrders} open now", "utensils", StatusTone.Info,
                ModuleRegistry.Orders),
            new KpiCard("Average order value", aov is { } value ? Rupees.Format(value) : "—",
                aov is null ? "no bills settled yet" : $"sales ÷ {Plural.Count(d.BillsToday, "bill")} settled", "star", StatusTone.Info,
                ModuleRegistry.Reports, ReportKeys.DailySales),
            new KpiCard("Occupied tables", $"{d.ActiveTables} / {d.TotalTables}", $"{occupancy * 100:0}% occupancy", "table", StatusTone.Warning,
                ModuleRegistry.Tables, Progress: occupancy),

            // Phase 22 F4: today's live expenses; the detail is "sales minus expenses" so far, the card opens the P&L.
            new KpiCard("Expenses today", Rupees.Format(d.ExpensesToday),
                d.ExpensesToday == 0 ? "none recorded yet" : $"{Rupees.Format(d.TodaySales - d.ExpensesToday)} after expenses", "shopping-bag",
                StatusTone.Neutral, ModuleRegistry.Reports, ReportKeys.ProfitLoss),
        };
    }

    private async Task LoadActiveOrdersAsync()
    {
        var result = await _orders.GetActiveAsync();
        if (!result.Success || result.Data is null)
        {
            OrdersError = result.IsConnectionFailure ? "Connection unavailable." : result.Message;
            return;
        }

        OrdersError = null;
        _activeOrders = result.Data;
        ActiveOrderCount = _activeOrders.Count;
        BuildOrderStatusSlices();
        BuildOperations();
        RebuildOrderFilters();
        ApplyOrderFilters();
    }

    private void BuildOrderStatusSlices()
    {
        var counts = ActiveOrderQueries.CountByStatus(_activeOrders);
        var total = counts.Sum(c => c.Count);
        var slices = new List<StatusSlice>();
        var angle = 0d;
        foreach (var ((status, count), index) in counts.Select((c, i) => (c, i)))
        {
            var sweep = total == 0 ? 0 : (double)count / total * 360;
            slices.Add(new StatusSlice(StatusPresentation.For(status), count, $"{(total == 0 ? 0 : count * 100.0 / total):0}%", index % ChartColours,
                ChartGeometry.RingSegment(angle, sweep, 72, 20)));
            angle += sweep;
        }

        Replace(OrderStatusSlices, slices);
    }

    /// <summary>Orders in the kitchen longer than this are "late" on the command centre (the KDS default late threshold).</summary>
    public const int LateOrderMinutes = 20;

    private void BuildOperations()
    {
        var d = _lastDashboard;
        var now = DateTime.UtcNow;
        var items = new List<OpsItem>();
        if (d is not null)
        {
            var free = Math.Max(0, d.TotalTables - d.ActiveTables);
            items.Add(new OpsItem("Tables", $"{d.ActiveTables} / {d.TotalTables}", free == 0 ? "floor is full" : $"{free} free", "table",
                free == 0 && d.TotalTables > 0 ? StatusTone.Warning : StatusTone.Info, ModuleRegistry.Tables));
            items.Add(new OpsItem("Kitchen queue", d.PendingKitchenTickets.ToString(CultureInfo.CurrentCulture),
                d.AverageTicketMinutes > 0 ? $"avg {d.AverageTicketMinutes:0} min per ticket" : "tickets waiting", "flame",
                d.PendingKitchenTickets > 0 ? StatusTone.Warning : StatusTone.Neutral, ModuleRegistry.KitchenDisplay));
        }

        var late = _activeOrders.Count(o => o.Status is OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing
            && (now - ActiveOrderQueries.Since(o)).TotalMinutes >= LateOrderMinutes);
        items.Add(new OpsItem("Late orders", late.ToString(CultureInfo.CurrentCulture), $"in kitchen over {LateOrderMinutes} min", "clock",
            late > 0 ? StatusTone.Danger : StatusTone.Success, ModuleRegistry.KitchenDisplay));
        var ready = _activeOrders.Count(o => o.Status == OrderStatus.Ready);
        items.Add(new OpsItem("Pickups pending", ready.ToString(CultureInfo.CurrentCulture), "ready, not yet served", "check",
            ready > 0 ? StatusTone.Warning : StatusTone.Neutral, ModuleRegistry.Orders));
        var billing = _activeOrders.Where(o => o.Status is OrderStatus.BillRequested or OrderStatus.Billed).ToList();
        items.Add(new OpsItem("Bills waiting", billing.Count.ToString(CultureInfo.CurrentCulture),
            billing.Count == 0 ? "none to settle" : Rupees.Format(billing.Sum(o => o.ApproxTotal)) + " to collect", "receipt",
            billing.Count > 0 ? StatusTone.Billing : StatusTone.Neutral, ModuleRegistry.Billing));
        if (d is not null)
        {
            var shifts = d.StaffOnDuty.Count(s => s.HasOpenShift);
            items.Add(new OpsItem("Cash shifts", shifts.ToString(CultureInfo.CurrentCulture), shifts == 0 ? "no counter open" : "open now", "lock",
                shifts == 0 ? StatusTone.Warning : StatusTone.Success));
        }

        Replace(Operations, items);
        OnPropertyChanged(nameof(HasOperations));
    }

    partial void OnSelectedOrderFilterChanged(OrderStatusFilter? value)
    {
        if (!_rebuildingOrders)
        {
            OrderPageIndex = 0;
            ApplyOrderFilters();
        }
    }

    partial void OnOrderSearchChanged(string value)
    {
        OrderPageIndex = 0;
        ApplyOrderFilters();
    }

    partial void OnSelectedOrderSortChanged(SortOption value) => ApplyOrderFilters();

    private void RebuildOrderFilters()
    {
        var current = SelectedOrderFilter?.Status;
        OrderFilters.Clear();
        OrderFilters.Add(new OrderStatusFilter(null, "All", _activeOrders.Count));
        foreach (var (status, count) in ActiveOrderQueries.CountByStatus(_activeOrders))
        {
            OrderFilters.Add(new OrderStatusFilter(status, StatusLabels.For(status), count));
        }

        _rebuildingOrders = true;
        try
        {
            SelectedOrderFilter = OrderFilters.FirstOrDefault(f => f.Status == current) ?? OrderFilters[0];
        }
        finally
        {
            _rebuildingOrders = false;
        }
    }

    private void ApplyOrderFilters()
    {
        var now = DateTime.UtcNow;
        var visible = ActiveOrderQueries.Apply(_activeOrders, SelectedOrderFilter?.Status, OrderSearch, SelectedOrderSort.Sort);
        FilteredOrderCount = visible.Count;
        var lastPage = Math.Max(0, (visible.Count - 1) / OrdersPageSize);
        if (OrderPageIndex > lastPage)
        {
            OrderPageIndex = lastPage;
        }

        Replace(ActiveOrderRows, ActiveOrderQueries.Page(visible, OrderPageIndex, OrdersPageSize)
            .Select(o => new OrderRow(o, ActiveOrderQueries.Elapsed(ActiveOrderQueries.Since(o), now), Rupees.Format(o.ApproxTotal))));
    }

    private async Task LoadTablesAsync()
    {
        var result = await _floor.GetMapAsync();
        if (!result.Success || result.Data is null)
        {
            return;
        }

        var map = result.Data;
        var tables = map.Sections.Where(s => s.IsActive).OrderBy(s => s.SortOrder)
            .SelectMany(s => s.Tables.Where(t => t.IsActive).OrderBy(t => t.Code, StringComparer.OrdinalIgnoreCase))
            .ToList();
        Replace(TableStatusCounts, tables.GroupBy(t => t.Status).OrderBy(g => (int)g.Key)
            .Select(g => new TableStatusCount(StatusPresentation.For(g.Key), g.Count())));
        // Attention first: tables with a live order before free ones, so the eight cards show what needs a manager.
        var shown = tables.OrderBy(t => t.Status is TableStatus.Available or TableStatus.OutOfService ? 1 : 0).Take(MaxTableCards).ToList();
        Replace(TableTiles, shown.Select(t =>
        {
            var tile = new TableTileViewModel(t, map.ServerTimeUtc);
            tile.UpdateElapsed(map.ServerTimeUtc);
            return tile;
        }));
        var more = tables.Count - shown.Count;
        MoreTablesText = more > 0 ? $"+{Plural.Count(more, "more table")} on the floor plan" : string.Empty;
        TablesSummary = Plural.Count(tables.Count, "table") + " · " + tables.Count(t => t.Status is not (TableStatus.Available or TableStatus.OutOfService)).ToString(CultureInfo.CurrentCulture) + " occupied";
        OnPropertyChanged(nameof(HasTables));
    }

    private async Task LoadActivityAsync()
    {
        if (!HasAuditAccess)
        {
            Replace(Activity, _notices.Items.Take(MaxActivity).Select(FromNotice));
            OnPropertyChanged(nameof(HasActivity));
            return;
        }

        var result = await _audit.QueryAsync(new AuditLogQuery { Page = 1, PageSize = MaxActivity });
        var rows = result is { Success: true, Data.Items: not null }
            ? result.Data.Items.OrderByDescending(r => r.TimestampUtc).Take(MaxActivity).Select(r =>
                new ActivityRow(AuditSentences.TimeText(r.TimestampUtc), AuditSentences.Describe(r), AuditSentences.ToneFor(r.Action), IsLive: false))
            : _notices.Items.Take(MaxActivity).Select(FromNotice);
        Replace(Activity, rows);
        OnPropertyChanged(nameof(HasActivity));
    }

    private static ActivityRow FromNotice(NoticeItem notice) => new(
        notice.ReceivedAt.ToString("HH:mm", CultureInfo.CurrentCulture),
        string.IsNullOrWhiteSpace(notice.SentBy) ? notice.Message : $"{notice.SentBy}: {notice.Message}",
        notice.Level switch { NoticeLevel.Critical => StatusTone.Danger, NoticeLevel.Warning => StatusTone.Warning, _ => StatusTone.Info },
        IsLive: true);

    // A notice that arrives while the dashboard is open goes on top of the activity list (D10), the oldest row drops off.
    private void OnNoticesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems is null)
        {
            return;
        }

        foreach (var item in e.NewItems.OfType<NoticeItem>().Reverse())
        {
            Activity.Insert(0, FromNotice(item));
        }

        while (Activity.Count > MaxActivity)
        {
            Activity.RemoveAt(Activity.Count - 1);
        }

        OnPropertyChanged(nameof(HasActivity));
    }

    private void OnConnectionChanged(object? sender, ConnectionStatus status) => ConnectionDisplay = ConnectionDisplayFor(status);

    private async Task LoadKitchenAsync(DateOnly day)
    {
        var result = await _api.GetRowsAsync<KitchenPerformanceRowDto>(ReportKeys.Kitchen, day, day);
        var rows = result is { Success: true, Data: not null } ? result.Data.Where(r => r.Tickets > 0).ToList() : new List<KitchenPerformanceRowDto>();
        var tickets = rows.Sum(r => r.Tickets);
        KitchenAveragePrep = tickets == 0 ? "—" : $"{rows.Sum(r => r.AveragePrepMinutes * r.Tickets) / tickets:0.#} min";
        KitchenLatePercent = tickets == 0 ? "—" : $"{(decimal)rows.Sum(r => r.LateTickets) * 100 / tickets:0.#}%";
        Replace(KitchenStations, rows.Select(r => new KitchenStationRow(r.Station, r.Tickets.ToString(CultureInfo.CurrentCulture),
            $"{r.AveragePrepMinutes:0.#} min", $"{r.LatePercent:0.#}%", r.LateTickets > 0)));
        OnPropertyChanged(nameof(HasKitchen));
    }

    public static DutyRow BuildDutyRow(StaffOnDutyDto s)
    {
        var parts = new List<string>();
        if (s.IsOnline)
        {
            parts.Add(s.Devices.Count == 0 ? "online" : "online on " + string.Join(", ", s.Devices));
        }

        if (s.HasOpenShift)
        {
            parts.Add(string.IsNullOrEmpty(s.ShiftDeviceName) ? "open shift" : "open shift on " + s.ShiftDeviceName);
        }

        if (s.ActiveOrders > 0)
        {
            parts.Add(s.ActiveOrders.ToString(CultureInfo.CurrentCulture) + (s.ActiveOrders == 1 ? " active order" : " active orders"));
        }

        return new DutyRow(s.UserName, string.Join(", ", s.Roles), string.Join(" · ", parts), s.IsOnline);
    }

    private async Task LoadStaffAsync(DateOnly day)
    {
        var result = await _api.GetRowsAsync<WaiterPerformanceRowDto>(ReportKeys.Waiters, day, day);
        var rows = result is { Success: true, Data: not null } ? result.Data.OrderByDescending(r => r.NetSales).Take(6) : Enumerable.Empty<WaiterPerformanceRowDto>();
        Replace(Staff, rows.Select(r => new StaffRow(r.WaiterName, r.Orders.ToString(CultureInfo.CurrentCulture), Rupees.Format(r.NetSales))));
        OnPropertyChanged(nameof(HasStaff));
    }

    private async Task LoadDevicesAsync()
    {
        if (!ShowDevices)
        {
            return;
        }

        var result = await _devices.ListAsync();
        var active = result is { Success: true, Data: not null } ? result.Data.Where(x => x.IsActive).ToList() : new List<DeviceDto>();
        var online = active.Count(x => x.IsOnline);
        DevicesSummary = active.Count == 0 ? "No terminals registered" : $"{online} online · {active.Count - online} offline";
        var more = active.Count - MaxDevicesShown;
        MoreDevicesText = more > 0 ? $"+ {more} more terminal{(more == 1 ? string.Empty : "s")} on the Devices page" : string.Empty;
        Replace(Devices, active.OrderByDescending(x => x.IsOnline).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(MaxDevicesShown).Select(x => new DeviceRow(
            x.Name, x.Type.ToString(), x.IsOnline ? "Online" : x.LastSeenAtUtc is { } seen ? "Seen " + seen.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.CurrentCulture) : "Never seen", x.IsOnline)));
        OnPropertyChanged(nameof(HasDevices));
    }

    // Today's net takings per payment method, from the payments report (no extra endpoint). Optional: the rest of
    // the dashboard stays when it cannot load.
    private async Task LoadPaymentSplitAsync(DateOnly day)
    {
        var result = await _api.GetRowsAsync<PaymentSummaryRowDto>(ReportKeys.Payments, day, day);
        var rows = result is { Success: true, Data: not null }
            ? result.Data.Where(r => r.Net > 0).OrderByDescending(r => r.Net).ToList()
            : new List<PaymentSummaryRowDto>();
        var total = rows.Sum(r => r.Net);
        var slices = new List<ChartSlice>();
        var angle = 0d;
        foreach (var (row, index) in rows.Select((r, i) => (r, i)))
        {
            var sweep = (double)(row.Net / total) * 360;
            slices.Add(new ChartSlice(row.Method, Rupees.Format(row.Net), $"{row.Net / total * 100:0}%", index % ChartColours,
                ChartGeometry.RingSegment(angle, sweep, 72, 20)));
            angle += sweep;
        }

        Replace(PaymentSlices, slices);
        PaymentTotal = Rupees.Compact(total);
        OnPropertyChanged(nameof(HasPayments));
    }

    // D11: the top items' pictures come from the menu already cached on this terminal (ImageUrl), matched by name; an
    // item without a picture keeps its initials. Nothing is fetched from a new endpoint.
    private async Task LoadThumbnailsAsync()
    {
        var entries = _menuCache.Menu?.Items;
        if (entries is null || TopItems.Count == 0)
        {
            return;
        }

        for (var i = 0; i < TopItems.Count; i++)
        {
            var row = TopItems[i];
            var url = entries.FirstOrDefault(e => string.Equals(e.Name, row.Name, StringComparison.OrdinalIgnoreCase))?.ImageUrl;
            if (string.IsNullOrEmpty(url))
            {
                continue;
            }

            var file = await _menuCache.GetImageFileAsync(url);
            if (file is not null && i < TopItems.Count && ReferenceEquals(TopItems[i], row))
            {
                TopItems[i] = row with { ImageFile = file };
            }
        }
    }

    private async Task LoadMineAsync()
    {
        var dayTask = _api.GetMyDayAsync();
        var myTablesTask = _floor.GetMyTablesAsync();
        await Task.WhenAll(dayTask, myTablesTask);

        var result = await dayTask;
        var myTablesResult = await myTablesTask;

        if (myTablesResult is { Success: true, Data: { } overview })
        {
            Replace(MyTables, overview.Tables.Select(MyTableRow.From));
            MyTablesSummary = overview.TableCount == 0
                ? "No active tables assigned to you."
                : $"{Plural.Count(overview.TableCount, "table")} · {Plural.Count(overview.TotalGuestCount, "guest")} · {Plural.Count(overview.ActiveOrderCount, "active order")} · {Rupees.Format(overview.TotalOrderAmount)}";
            OnPropertyChanged(nameof(HasMyTables));
        }

        await LoadWaiterHomeAsync();

        if (!result.Success || result.Data is null)
        {
            ErrorMessage = result.IsConnectionFailure ? "Connection unavailable. Figures will refresh when the server is back." : result.Message;
            return;
        }

        var d = result.Data;
        ErrorMessage = null;
        RefreshCount++;
        BusinessDayText = "Business day " + d.BusinessDay.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        UpdatedText = "Updated " + d.GeneratedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

        var servingTables = myTablesResult is { Success: true, Data: not null } ? myTablesResult.Data.TableCount : d.TablesServing;
        var activeOrders = myTablesResult is { Success: true, Data: not null } ? myTablesResult.Data.ActiveOrderCount : d.OpenOrders;
        var guestSummary = myTablesResult is { Success: true, Data: not null } && myTablesResult.Data.TableCount > 0
            ? $"{Plural.Count(myTablesResult.Data.TotalGuestCount, "guest")} active"
            : $"{d.CoversToday} guests today";

        Replace(Cards, new[]
        {
            new KpiCard("My orders today", d.OrdersToday.ToString(CultureInfo.CurrentCulture), $"{activeOrders} still open", "utensils", StatusTone.Info, ModuleRegistry.MyOrders),
            new KpiCard("My sales today", Rupees.Format(d.SalesToday), "settled bills", "receipt", StatusTone.Success),
            new KpiCard("My tables", servingTables.ToString(CultureInfo.CurrentCulture), guestSummary, "table", StatusTone.Warning, ModuleRegistry.Tables, TableMapViewModel.MyTablesMode),
        });
    }

    private async Task LoadWaiterHomeAsync()
    {
        Drafts?.Reload();
        ApiResult<WaiterHomeDto>? home;
        try
        {
            home = await _floor.GetWaiterHomeAsync();
        }
        catch (Exception)
        {
            return;
        }

        if (home is not { Success: true, Data: { } data })
        {
            return;
        }

        Replace(MyGroups, data.Groups.Select(WaiterGroupRow.From));
        Replace(ReadyTickets, data.ReadyTickets.Select(WaiterTicketRow.From));
        Replace(PendingTickets, data.PendingTickets.Select(t => WaiterPendingRow.From(t, DateTime.UtcNow)));
        OnPropertyChanged(nameof(HasPendingTickets));
        _ = LoadPickedTicketsAsync();
        Replace(HeldGroups, data.HeldOrders.Select(WaiterGroupRow.From));
        _heldById.Clear();
        foreach (var held in data.HeldOrders)
        {
            _heldById[held.Id] = held;
        }

        Replace(AvailableTables, data.AvailableTables.Select(WaiterFreeTableRow.From));
        OnPropertyChanged(nameof(HasAvailableTables));
        WaiterHomeSummary = $"{Plural.Count(data.Groups.Count, "group")} · {data.PendingTickets.Count} in kitchen · {data.ReadyTickets.Count} ready · {data.BillRequests.Count} payment pending · {data.HeldOrders.Count} held · {data.AvailableTableCount} free tables";
        OnPropertyChanged(nameof(HasMyGroups));
        OnPropertyChanged(nameof(HasReadyTickets));
        OnPropertyChanged(nameof(HasHeldGroups));
    }

    // Phase 7 gap (pickup history): the tickets this waiter confirmed today, newest first. The kitchen's completed list is the source; a role that
    // may not read it (or an older server) simply gets no section.
    private async Task LoadPickedTicketsAsync()
    {
        if (_kitchen is null || string.IsNullOrWhiteSpace(_userName))
        {
            return;
        }

        try
        {
            var completed = await _kitchen.GetCompletedAsync(null);
            if (completed is not { Success: true, Data: { } list })
            {
                return;
            }

            Replace(PickedTickets, list.Tickets
                .Where(t => t.Status == KitchenOrderStatus.Completed && string.Equals(t.WaiterName, _userName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(t => t.CompletedAtUtc)
                .Take(10)
                .Select(WaiterPickedRow.From));
            OnPropertyChanged(nameof(HasPickedTickets));
        }
        catch (Exception)
        {
            // History is a convenience; the home keeps working without it.
        }
    }


    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }

    private async Task RunTimerAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
