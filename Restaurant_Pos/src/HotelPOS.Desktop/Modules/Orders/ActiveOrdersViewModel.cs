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
using HotelPOS.Desktop.Services.Ui;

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
    private readonly IKitchenApi? _kitchenApi;
    private readonly INotificationService? _notifications;
    private readonly List<IDisposable> _subscriptions = new();
    private List<OrderSummaryDto> _all = new();
    private int _refreshing;

    public const int HistoryPageSize = 50;

    public ActiveOrdersViewModel(IOrdersApi ordersApi, IRealtimeClient realtime, INavigationService navigation, IAuthSession session, IBillingApi? billingApi = null, ILocalDraftStore? drafts = null,
        IKitchenApi? kitchenApi = null, INotificationService? notifications = null)
    {
        if (drafts is not null)
        {
            Drafts = new DraftListViewModel(drafts, ordersApi, navigation, session.User?.Id ?? 0);
        }

        _ordersApi = ordersApi;
        _realtime = realtime;
        _navigation = navigation;
        _billingApi = billingApi;
        _kitchenApi = kitchenApi;
        _notifications = notifications;
        var roles = session.User?.Roles ?? Array.Empty<string>();
        CanTakePayment = roles.Any(r => r is Roles.Cashier or Roles.Manager or Roles.Admin);
        CanOpenTables = roles.Any(r => r is Roles.Waiter or Roles.Cashier or Roles.Manager or Roles.Admin);
        // Admin never holds kitchen.handover (its kitchen view stays read-only); cashiers and managers do.
        CanHandOver = session.User?.Permissions.Contains(Permissions.KitchenHandover) == true;
        _selectedScope = OrderListActions.Scopes[0];
        Filters.Add(new OrderStatusFilter(null, "All", 0));
        _selectedFilter = Filters[0];
        ChannelFilters.Add(new OrderChannelFilter(null, "All", 0));
        _selectedChannelFilter = ChannelFilters[0];
    }

    public bool CanHandOver { get; }

    // ---- Client UAT 2026-12-09: Active / Completed (history, paged on the server) ----

    public IReadOnlyList<OrderScopeOption> Scopes => OrderListActions.Scopes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHistory), nameof(IsActiveScope), nameof(EmptyTitle), nameof(EmptyMessage), nameof(HasPreviousPage), nameof(HasNextPage), nameof(PageText))]
    private OrderScopeOption? _selectedScope;

    public bool IsHistory => SelectedScope?.Scope == OrderListScope.History;

    public bool IsActiveScope => !IsHistory;

    public string EmptyTitle => IsHistory ? "No completed orders" : "No active orders";

    public string EmptyMessage => IsHistory
        ? "Completed and cancelled orders appear here. Try another channel or clear the search."
        : "Orders appear here as soon as a waiter opens one. Try another status or clear the search.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviousPage), nameof(PageText))]
    private int _page = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNextPage), nameof(PageText))]
    private int _historyTotal;

    public bool HasPreviousPage => IsHistory && Page > 1;

    public bool HasNextPage => IsHistory && Page * HistoryPageSize < HistoryTotal;

    public string PageText => IsHistory && HistoryTotal > HistoryPageSize ? $"Page {Page} of {(HistoryTotal + HistoryPageSize - 1) / HistoryPageSize}" : string.Empty;

    partial void OnSelectedScopeChanged(OrderScopeOption? value)
    {
        Page = 1;
        SelectedRow = null;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private Task NextPageAsync()
    {
        if (!HasNextPage)
        {
            return Task.CompletedTask;
        }

        Page++;
        return RefreshAsync();
    }

    [RelayCommand]
    private Task PreviousPageAsync()
    {
        if (!HasPreviousPage)
        {
            return Task.CompletedTask;
        }

        Page--;
        return RefreshAsync();
    }

    // ---- the selected order's separate states, from the server's derivation (never from Status alone) ----

    public StatusDisplay SelectedChannelDisplay => SelectedRow?.ChannelDisplay ?? default;

    public StatusDisplay SelectedKitchenDisplay => SelectedRow?.KitchenDisplay ?? default;

    public StatusDisplay SelectedPaymentDisplay => SelectedRow?.PaymentDisplay ?? default;

    public StatusDisplay SelectedFulfillmentDisplay => SelectedRow?.FulfillmentDisplay ?? default;

    public string SelectedBalanceText => SelectedRow?.Order is { BalanceDue: > 0 } o
        ? $"Paid {Money.Format(o.PaidAmount)} · {Money.Format(o.BalanceDue)} still due"
        : string.Empty;

    public bool CanHandOverSelection => !IsHistory && CanHandOver && _kitchenApi is not null && SelectedRow?.Order is { } o && OrderListActions.MayHandOver(o);

    public bool CanViewReceiptSelection => CanTakePayment && SelectedRow?.Order is { } o && OrderListActions.HasReceipt(o);

    [RelayCommand]
    private async Task HandOverSelectedAsync()
    {
        if (SelectedRow is not { } row || !CanHandOverSelection || _kitchenApi is null)
        {
            return;
        }

        var (ok, message) = await OrderListActions.HandOverAsync(row.Order, _ordersApi, _kitchenApi);
        if (ok)
        {
            ErrorMessage = null;
            _notifications?.Success(message);
        }
        else
        {
            ErrorMessage = message;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private Task ReceiptSelectedAsync() =>
        SelectedRow is { } row && CanViewReceiptSelection ? OrderListActions.OpenReceiptAsync(row.Order, _navigation) : Task.CompletedTask;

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
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(OpenButtonText), nameof(CanOpenSelection), nameof(CanContinueSelection), nameof(CanBillSelection), nameof(BillButtonText),
        nameof(SelectedChannelDisplay), nameof(SelectedKitchenDisplay), nameof(SelectedPaymentDisplay), nameof(SelectedFulfillmentDisplay), nameof(SelectedBalanceText),
        nameof(CanHandOverSelection), nameof(CanViewReceiptSelection), nameof(DetailTitle), nameof(DetailSubtitle), nameof(DetailTotalText), nameof(DetailTotalLabel))]
    private OrderRow? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail), nameof(DetailTitle), nameof(DetailSubtitle), nameof(DetailTotalText), nameof(DetailTotalLabel), nameof(DetailNotes), nameof(HasDetailNotes),
        nameof(DetailCustomerText), nameof(HasDetailCustomer), nameof(DetailTickets), nameof(HasDetailTickets))]
    private OrderDetailDto? _detail;

    [ObservableProperty]
    private string? _detailError;

    public bool HasSelection => SelectedRow is not null;

    public bool HasDetail => Detail is not null;

    public string OpenButtonText => SelectedRow?.IsDraft == true ? "Resume draft" : "Open table";

    // A takeaway or delivery has no table to open: its pane offers Continue order and Bill instead (UAT-05).
    public bool CanOpenSelection => SelectedRow?.IsDraft == true
        || (!IsHistory && CanOpenTables && SelectedRow?.Order is { TableId: not null } open && !OrderNavigation.IsPacked(open.OrderType));

    // UAT-05: add items to the selected order (a new KOT batch on the same order; a supplemental order once paid). Held orders use Resume draft.
    public bool CanContinueSelection => !IsHistory && CanOpenTables && SelectedRow is { IsDraft: false } row && OrderNavigation.CanContinue(row.Order.Status);

    // The counter takes the selected takeaway or delivery to its bill; only when asked to (looking at an order never requests a bill), and
    // only while money is owed: a paid order that is still cooking has nothing left to bill (client UAT 2026-12-09).
    public bool CanBillSelection => !IsHistory && CanTakePayment && _billingApi is not null && SelectedRow?.Order is { TableId: null } order
        && OrderListActions.MayBill(order);

    public string BillButtonText => SelectedRow?.Order.Status is OrderStatus.BillRequested or OrderStatus.Billed ? "Open bill" : "Bill now";

    // The delivery's customer, so nobody has to ask for it again.
    public string DetailCustomerText => Detail is { OrderType: OrderType.Delivery } d
        ? string.Join(" · ", new[] { d.CustomerName, d.CustomerPhone, d.DeliveryAddress, d.DeliveryNotes }.Where(s => !string.IsNullOrWhiteSpace(s)))
        : string.Empty;

    public bool HasDetailCustomer => DetailCustomerText.Length > 0;

    // Kitchen ticket history: one line per KOT batch with its station and state.
    public IReadOnlyList<string> DetailTickets => Detail?.Tickets.OrderBy(t => t.BatchNumber).ThenBy(t => t.Id)
        .Select(t => $"{t.TicketNumber} · {TicketLabel(t.Status)}").ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    // A finished ticket of a takeaway or delivery was handed over at the counter; "Picked" is the waiter's word for a dine-in.
    private string TicketLabel(KitchenOrderStatus status) =>
        status == KitchenOrderStatus.Completed && Detail is { OrderType: not OrderType.DineIn } ? "Handed over" : StatusLabels.For(status);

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

    // The bill total once the order has a bill (split bills: the summary's sum of every part), the items' estimate before.
    public string DetailTotalText => SelectedRow?.Order is { BillTotal: { } billed } ? Money.Format(billed)
        : Detail is { } d ? Money.Format(d.ApproxSubtotal) : string.Empty;

    public string DetailTotalLabel => SelectedRow?.Order.BillTotal is not null ? "Bill total" : "Approx. subtotal";

    public string DetailNotes => Detail?.Notes ?? string.Empty;

    public bool HasDetailNotes => !string.IsNullOrWhiteSpace(Detail?.Notes);

    public async Task OnNavigatedToAsync(object? parameter)
    {
        // Client UAT 2026-12-09: kitchen ticket, payment and handover events too, so a paid order's kitchen badge and its move to History
        // follow at once (one coalesced reload per burst).
        foreach (var eventName in OrderListActions.RefreshEvents)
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
            // A scope, page or search change during a load runs once more afterwards instead of being lost.
            _refreshAgain = true;
            return;
        }

        IsBusy = true;
        try
        {
            if (IsHistory)
            {
                // History is paged and searched on the server (it grows every day); the channel chip narrows the query too.
                var page = await _ordersApi.ListAsync(new OrderQuery
                {
                    Scope = OrderListScope.History,
                    OrderType = SelectedChannelFilter?.Channel,
                    Search = string.IsNullOrWhiteSpace(Search) ? null : Search,
                    Page = Page,
                    PageSize = HistoryPageSize,
                });
                if (!page.Success || page.Data is null)
                {
                    ErrorMessage = page.IsConnectionFailure ? "Connection unavailable. The list will refresh when the server is back." : page.Message;
                    return;
                }

                ErrorMessage = null;
                _all = page.Data.Items.ToList();
                HistoryTotal = page.Data.TotalCount;
            }
            else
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
            }

            RebuildFilters();
            ApplyFilters();
        }
        finally
        {
            IsBusy = false;
            Interlocked.Exchange(ref _refreshing, 0);
        }

        if (_refreshAgain)
        {
            _refreshAgain = false;
            await RefreshAsync();
        }
    }

    private bool _refreshAgain;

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
        if (_rebuilding)
        {
            return;
        }

        if (IsHistory)
        {
            Page = 1;
            _ = RefreshAsync();
        }
        else
        {
            ApplyFilters();
        }
    }

    partial void OnSearchChanged(string value)
    {
        if (IsHistory)
        {
            Page = 1;
            ScheduleRefresh();
        }
        else
        {
            ApplyFilters();
        }
    }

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

        // Clearing a chip list makes its ListBox push a null selection through the binding. That must not count as the user's choice:
        // in History it would start another server reload, whose rebuild clears the chips again (an endless reload loop).
        _rebuilding = true;
        try
        {
            Filters.Clear();
            Filters.Add(new OrderStatusFilter(null, "All", _all.Count));
            foreach (var (status, count) in ActiveOrderQueries.CountByStatus(_all))
            {
                Filters.Add(new OrderStatusFilter(status, StatusLabels.For(status), count));
            }

            // History is one server page: its chips carry no counts (they would count the page, not the history).
            var counted = IsHistory ? new List<OrderSummaryDto>() : _all;
            ChannelFilters.Clear();
            ChannelFilters.Add(new OrderChannelFilter(null, "All", counted.Count));
            ChannelFilters.Add(new OrderChannelFilter(OrderType.DineIn, "Dine-In", counted.Count(o => o.OrderType == OrderType.DineIn)));
            ChannelFilters.Add(new OrderChannelFilter(OrderType.Takeaway, "Takeaway", counted.Count(o => o.OrderType == OrderType.Takeaway)));
            ChannelFilters.Add(new OrderChannelFilter(OrderType.Delivery, "Delivery", counted.Count(o => o.OrderType == OrderType.Delivery)));

            // Keep the chip the manager had chosen; a status that has no order left falls back to All.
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
        // History arrives filtered, searched and ordered (newest closed first) by the server.
        var visible = IsHistory
            ? _all
            : ActiveOrderQueries.Apply(_all, SelectedFilter?.Status, Search, SelectedSort.Sort, SelectedChannelFilter?.Channel);
        var selectedId = SelectedRow?.Order.Id;
        // Clearing the rows makes the grid push SelectedRow = null through its binding; while rebuilding that must not wipe the pane.
        _rebuilding = true;
        try
        {
            Rows.Clear();
            foreach (var order in visible)
            {
                Rows.Add(OrderRow.Create(order, now) with
                {
                    CanHandOver = !IsHistory && CanHandOver && _kitchenApi is not null && OrderListActions.MayHandOver(order),
                    CanViewReceipt = CanTakePayment && OrderListActions.HasReceipt(order),
                });
            }

            SelectedRow = selectedId is { } id ? Rows.FirstOrDefault(r => r.Order.Id == id) : null;
        }
        finally
        {
            _rebuilding = false;
        }

        // Client UAT 2026-12-09: the selected order is read again after every live change, so its tickets, kitchen and payment states in the
        // pane follow the kitchen and the counter (it used to go blank after a refresh). An order that left the list closes the pane.
        if (selectedId is not null)
        {
            _ = LoadDetailAsync(SelectedRow);
        }

        IsEmpty = Rows.Count == 0;
        SummaryText = IsHistory
            ? Plural.Count(HistoryTotal, "completed order")
            : visible.Count == _all.Count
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
