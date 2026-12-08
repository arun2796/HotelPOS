using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Realtime;

namespace HotelPOS.Desktop.Modules.Orders;

/// <summary>One chip above the Orders list: a status (or all) with how many active orders carry it.</summary>
public sealed record OrderStatusFilter(OrderStatus? Status, string Label, int Count)
{
    public string Text => $"{Label} ({Count})";
}

public sealed record OrderChannelFilter(OrderType? Channel, string Label, int Count)
{
    public string Text => Count > 0 ? $"{Label} ({Count})" : Label;
}

/// <summary>One line of the detail pane: an order item with its modifiers and note, as the kitchen saw it.</summary>
public sealed record OrderDetailLine(OrderItemDto Item)
{
    public int Quantity => Item.Quantity;

    public string Name => Item.DisplayName;

    public string Modifiers => string.Join(", ", Item.Modifiers.Select(m => m.Name));

    public string Note => Item.Notes ?? string.Empty;

    public string PriceText => Money.Format(Item.LineTotal);

    public bool IsCancelled => Item.Status == OrderItemStatus.Cancelled;

    public StatusDisplay Display => StatusPresentation.For(Item.Status);
}

/// <summary>
/// Phase 21 A1: every active order in the restaurant (managers), over the existing <c>GET api/orders/active</c>: search,
/// status chips, sort and a detail pane with the items from <c>GET api/orders/{id}</c>. "View" opens the table, as My Orders does.
/// </summary>
public sealed partial class ActiveOrdersViewModel : ViewModelBase, INavigationAware, ISafetyPolled, IDisposable
{
    private readonly IOrdersApi _ordersApi;
    private readonly IRealtimeClient _realtime;
    private readonly INavigationService _navigation;
    private readonly IBillingApi? _billingApi;
    private readonly List<IDisposable> _subscriptions = new();
    private List<OrderSummaryDto> _all = new();
    private int _refreshing;

    public ActiveOrdersViewModel(IOrdersApi ordersApi, IRealtimeClient realtime, INavigationService navigation, IAuthSession session, IBillingApi? billingApi = null, ILocalDraftStore? drafts = null)
    {
        if (drafts is not null)
        {
            Drafts = new DraftListViewModel(drafts, ordersApi, navigation, session.User?.Id ?? 0);
        }

        _ordersApi = ordersApi;
        _realtime = realtime;
        _navigation = navigation;
        _billingApi = billingApi;
        var roles = session.User?.Roles ?? Array.Empty<string>();
        CanTakePayment = roles.Any(r => r is Roles.Cashier or Roles.Manager or Roles.Admin);
        CanOpenTables = roles.Any(r => r is Roles.Waiter or Roles.Cashier or Roles.Manager or Roles.Admin);
        Filters.Add(new OrderStatusFilter(null, "All", 0));
        _selectedFilter = Filters[0];
        ChannelFilters.Add(new OrderChannelFilter(null, "All", 0));
        _selectedChannelFilter = ChannelFilters[0];
    }

    /// <summary>The unsent orders on this terminal (Unsent / Waiting for confirmation / Failed), when a draft store is available.</summary>
    public DraftListViewModel? Drafts { get; }

    public bool CanOpenTables { get; }

    public bool CanTakePayment { get; }

    public ObservableCollection<OrderRow> Rows { get; } = new();

    public ObservableCollection<OrderStatusFilter> Filters { get; } = new();

    public ObservableCollection<OrderChannelFilter> ChannelFilters { get; } = new();

    public IReadOnlyList<SortOption> SortOptions => ActiveOrderQueries.SortOptions;

    public ObservableCollection<OrderDetailLine> DetailLines { get; } = new();

    [ObservableProperty]
    private OrderStatusFilter? _selectedFilter;

    [ObservableProperty]
    private OrderChannelFilter? _selectedChannelFilter;

    [ObservableProperty]
    private string _search = string.Empty;

    [ObservableProperty]
    private SortOption _selectedSort = ActiveOrderQueries.SortOptions[0];

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(OpenButtonText), nameof(CanOpenSelection), nameof(CanContinueSelection), nameof(CanBillSelection), nameof(BillButtonText))]
    private OrderRow? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail), nameof(DetailTitle), nameof(DetailSubtitle), nameof(DetailTotalText), nameof(DetailNotes), nameof(HasDetailNotes),
        nameof(DetailCustomerText), nameof(HasDetailCustomer), nameof(DetailTickets), nameof(HasDetailTickets))]
    private OrderDetailDto? _detail;

    [ObservableProperty]
    private string? _detailError;

    public bool HasSelection => SelectedRow is not null;

    public bool HasDetail => Detail is not null;

    public string OpenButtonText => SelectedRow?.IsDraft == true ? "Resume draft" : "Open table";

    // A takeaway or delivery has no table to open: its pane offers Continue order and Bill instead (UAT-05).
    public bool CanOpenSelection => SelectedRow?.IsDraft == true || (CanOpenTables && SelectedRow?.Order is { TableId: not null } open && !OrderNavigation.IsPacked(open.OrderType));

    // UAT-05: add items to the selected order (a new KOT batch on the same order; a supplemental order once paid). Held orders use Resume draft.
    public bool CanContinueSelection => CanOpenTables && SelectedRow is { IsDraft: false } row && OrderNavigation.CanContinue(row.Order.Status);

    // The counter takes the selected takeaway or delivery to its bill; only when asked to (looking at an order never requests a bill).
    public bool CanBillSelection => CanTakePayment && _billingApi is not null && SelectedRow?.Order is { TableId: null } order
        && order.Status is OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing or OrderStatus.Ready or OrderStatus.Served or OrderStatus.BillRequested or OrderStatus.Billed;

    public string BillButtonText => SelectedRow?.Order.Status is OrderStatus.BillRequested or OrderStatus.Billed ? "Open bill" : "Bill now";

    // The delivery's customer, so nobody has to ask for it again.
    public string DetailCustomerText => Detail is { OrderType: OrderType.Delivery } d
        ? string.Join(" · ", new[] { d.CustomerName, d.CustomerPhone, d.DeliveryAddress, d.DeliveryNotes }.Where(s => !string.IsNullOrWhiteSpace(s)))
        : string.Empty;

    public bool HasDetailCustomer => DetailCustomerText.Length > 0;

    // Kitchen ticket history: one line per KOT batch with its station and state.
    public IReadOnlyList<string> DetailTickets => Detail?.Tickets.OrderBy(t => t.BatchNumber).ThenBy(t => t.Id)
        .Select(t => $"{t.TicketNumber} · {StatusLabels.For(t.Status)}").ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    public bool HasDetailTickets => DetailTickets.Count > 0;

    public string DetailTitle => Detail is { } d
        ? d.OrderType switch
        {
            OrderType.Takeaway => $"#{d.OrderNumber} · Takeaway",
            OrderType.Delivery => $"#{d.OrderNumber} · Delivery",
            _ => $"#{d.OrderNumber} · {d.TableCode}",
        }
        : SelectedRow?.Title ?? string.Empty;

    public string DetailSubtitle => Detail is { } d
        ? $"{d.WaiterName} · {Plural.Count(d.GuestCount, "guest")} · {StatusLabels.For(d.Status)}"
        : SelectedRow?.Detail ?? string.Empty;

    public string DetailTotalText => Detail is { } d ? Money.Format(d.ApproxSubtotal) : string.Empty;

    public string DetailNotes => Detail?.Notes ?? string.Empty;

    public bool HasDetailNotes => !string.IsNullOrWhiteSpace(Detail?.Notes);

    public async Task OnNavigatedToAsync(object? parameter)
    {
        foreach (var eventName in new[] { HubEvents.OrderCreated, HubEvents.OrderUpdated, HubEvents.OrderCancelled, HubEvents.TableStatusChanged, HubEvents.OrderReady, HubEvents.OrderServed, HubEvents.BillRequested })
        {
            _subscriptions.Add(_realtime.Subscribe<object>(eventName, _ => ScheduleRefresh()));
        }

        Drafts?.Reload();

        if (parameter is OrderStatus status)
        {
            SelectedFilter = Filters.FirstOrDefault(f => f.Status == status) ?? new OrderStatusFilter(status, StatusLabels.For(status), 0);
        }

        await RefreshAsync();

        // UAT-05: the Dashboard's (or a notification's) View of a takeaway or delivery lands here on that very order, filters cleared.
        if (parameter is OrderFocus focus)
        {
            await FocusAsync(focus.OrderId);
        }
    }

    private async Task FocusAsync(int orderId)
    {
        if (_all.All(o => o.Id != orderId))
        {
            ErrorMessage = "That order is no longer active.";
            return;
        }

        _rebuilding = true;
        try
        {
            Search = string.Empty;
            SelectedFilter = Filters[0];
            SelectedChannelFilter = ChannelFilters[0];
        }
        finally
        {
            _rebuilding = false;
        }

        ApplyFilters();
        SelectedRow = Rows.FirstOrDefault(r => r.Order.Id == orderId);
        await Task.CompletedTask;
    }

    public void OnNavigatedFrom() => Dispose();

    public void Dispose()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _liveRefresh?.Dispose();
        _liveRefresh = null;
    }

    // PERF: one order change raises several events (OrderUpdated, TableStatusChanged, OrderReady...). They now make one coalesced,
    // single-flight reload (250 ms) with a trailing run, instead of a GET per event where events landing mid-load were dropped.
    private RefreshCoordinator? _liveRefresh;

    private void ScheduleRefresh()
    {
        _liveRefresh ??= new RefreshCoordinator(RefreshAsync);
        _ = _liveRefresh.Request();
    }

    public async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _ordersApi.GetActiveAsync();
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.IsConnectionFailure
                    ? "Connection unavailable. The list will refresh when the server is back."
                    : result.Message;
                return;
            }

            ErrorMessage = null;
            _all = result.Data;
            RebuildFilters();
            ApplyFilters();
        }
        finally
        {
            IsBusy = false;
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    // Rebuilding the rows re-selects the same order; that must not reload its detail or re-run the filters.
    private bool _rebuilding;

    partial void OnSelectedFilterChanged(OrderStatusFilter? value)
    {
        if (!_rebuilding)
        {
            ApplyFilters();
        }
    }

    partial void OnSelectedChannelFilterChanged(OrderChannelFilter? value)
    {
        if (!_rebuilding)
        {
            ApplyFilters();
        }
    }

    partial void OnSearchChanged(string value) => ApplyFilters();

    partial void OnSelectedSortChanged(SortOption value) => ApplyFilters();

    partial void OnSelectedRowChanged(OrderRow? value)
    {
        if (!_rebuilding)
        {
            _ = LoadDetailAsync(value);
        }
    }

    private void RebuildFilters()
    {
        var current = SelectedFilter?.Status;
        var currentChannel = SelectedChannelFilter?.Channel;

        Filters.Clear();
        Filters.Add(new OrderStatusFilter(null, "All", _all.Count));
        foreach (var (status, count) in ActiveOrderQueries.CountByStatus(_all))
        {
            Filters.Add(new OrderStatusFilter(status, StatusLabels.For(status), count));
        }

        ChannelFilters.Clear();
        ChannelFilters.Add(new OrderChannelFilter(null, "All", _all.Count));
        ChannelFilters.Add(new OrderChannelFilter(OrderType.DineIn, "Dine-In", _all.Count(o => o.OrderType == OrderType.DineIn)));
        ChannelFilters.Add(new OrderChannelFilter(OrderType.Takeaway, "Takeaway", _all.Count(o => o.OrderType == OrderType.Takeaway)));
        ChannelFilters.Add(new OrderChannelFilter(OrderType.Delivery, "Delivery", _all.Count(o => o.OrderType == OrderType.Delivery)));

        // Keep the chip the manager had chosen; a status that has no order left falls back to All.
        _rebuilding = true;
        try
        {
            SelectedFilter = Filters.FirstOrDefault(f => f.Status == current) ?? Filters[0];
            SelectedChannelFilter = ChannelFilters.FirstOrDefault(f => f.Channel == currentChannel) ?? ChannelFilters[0];
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private void ApplyFilters()
    {
        var now = DateTime.UtcNow;
        var visible = ActiveOrderQueries.Apply(_all, SelectedFilter?.Status, Search, SelectedSort.Sort, SelectedChannelFilter?.Channel);
        var selectedId = SelectedRow?.Order.Id;
        Rows.Clear();
        foreach (var order in visible)
        {
            Rows.Add(new OrderRow(order, ActiveOrderQueries.Elapsed(ActiveOrderQueries.Since(order), now), Money.Format(order.ApproxTotal)));
        }

        if (selectedId is { } id)
        {
            _rebuilding = true;
            try
            {
                SelectedRow = Rows.FirstOrDefault(r => r.Order.Id == id);
            }
            finally
            {
                _rebuilding = false;
            }

            if (SelectedRow is null)
            {
                _ = LoadDetailAsync(null);
            }
        }

        IsEmpty = Rows.Count == 0;
        SummaryText = visible.Count == _all.Count
            ? Plural.Count(_all.Count, "active order")
            : $"{visible.Count} of {Plural.Count(_all.Count, "active order")}";
    }

    private async Task LoadDetailAsync(OrderRow? row)
    {
        if (row is null)
        {
            Detail = null;
            DetailLines.Clear();
            DetailError = null;
            return;
        }

        var result = await _ordersApi.GetAsync(row.Order.Id);
        if (SelectedRow?.Order.Id != row.Order.Id)
        {
            return;
        }

        if (!result.Success || result.Data is null)
        {
            Detail = null;
            DetailLines.Clear();
            DetailError = result.IsConnectionFailure ? "Connection unavailable. The items will load when the server is back." : result.Message;
            return;
        }

        DetailError = null;
        Detail = result.Data;
        DetailLines.Clear();
        foreach (var item in result.Data.Items.OrderBy(i => i.BatchNumber).ThenBy(i => i.Id))
        {
            DetailLines.Add(new OrderDetailLine(item));
        }
    }

    [RelayCommand]
    private Task RefreshListAsync() => RefreshAsync();

    [RelayCommand]
    private void CloseDetail() => SelectedRow = null;

    [RelayCommand]
    private void ClearSearch() => Search = string.Empty;

    /// <summary>"View" or "Resume": the table behind the order, or the builder for drafts.</summary>
    [RelayCommand]
    private async Task OpenAsync(OrderRow? row)
    {
        if (row is null)
        {
            return;
        }

        if (row.IsDraft)
        {
            var ctx = new OrderBuilderContext(
                row.Order.TableId,
                row.Order.TableCode ?? string.Empty,
                OrderBuilderMode.EditDraft,
                row.Order.GuestCount,
                row.Order.Id,
                row.Order.OrderNumber,
                row.Order.OrderType);
            await _navigation.NavigateToPageAsync<OrderBuilderViewModel>(ctx);
            return;
        }

        if (row.Order.TableId is null)
        {
            // UAT-05: takeaway or delivery. "View" shows the order here (items, tickets, customer) with Continue order and Bill; it used to
            // request the bill straight away, so looking at a takeaway sent it to billing and it could not be continued.
            SelectedRow = Rows.FirstOrDefault(r => r.Order.Id == row.Order.Id) ?? row;
            return;
        }

        if (row.Order.TableId is { } tableId && CanOpenTables)
        {
            await _navigation.NavigateToAsync(ModuleRegistry.Tables, tableId);
        }
    }

    [RelayCommand]
    private Task OpenSelectedTableAsync() => OpenAsync(SelectedRow);

    [RelayCommand]
    private Task ContinueSelectedAsync() => SelectedRow is { } row && CanContinueSelection
        ? OrderNavigation.ContinueAsync(_navigation, row.Order)
        : Task.CompletedTask;

    [RelayCommand]
    private async Task BillSelectedAsync()
    {
        if (SelectedRow is { } row && CanBillSelection)
        {
            ErrorMessage = await TablelessOrders.OpenAsync(row.Order, _navigation, _ordersApi, _billingApi, CanTakePayment);
        }
    }

    public static string FormatCreated(DateTime createdAtUtc) => createdAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
}
