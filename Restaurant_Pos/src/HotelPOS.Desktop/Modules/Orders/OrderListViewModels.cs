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

public sealed record OrderRow(OrderSummaryDto Order, string ElapsedText, string TotalText)
{
    public string Title => $"#{Order.OrderNumber} · {Order.TableCode}";

    public string StatusText => StatusLabels.For(Order.Status);

    public bool IsDraft => Order.Status == OrderStatus.Draft;

    public string ActionText => IsDraft ? "Resume" : "View";

    // UAT-05: set by the list for a takeaway or delivery when the user takes payments: a Bill button beside the card.
    public bool CanBill { get; init; }

    // Client UAT 2026-12-09: counter handover of the Ready food (kitchen.handover), and the receipt of a paid order.
    public bool CanHandOver { get; init; }

    public bool CanViewReceipt { get; init; }

    // Ready food waits for someone: the card is highlighted whether or not the order is paid.
    public bool IsReady => Order.Status == OrderStatus.Ready || Order.FulfillmentState == OrderFulfillmentState.AwaitingCollection;

    public string Detail => $"{Plural.Count(Order.ItemCount, "item")} · {Plural.Count(Order.GuestCount, "guest")} · {Order.WaiterName}";

    /// <summary>Badge for a status column (Phase 21): label, tone and icon from the single status map.</summary>
    public StatusDisplay Display => StatusPresentation.For(Order.Status);

    // Client UAT 2026-12-09: channel, kitchen and payment are separate badges, each from its own authoritative source.
    public StatusDisplay ChannelDisplay => StatusPresentation.For(Order.OrderType);

    public StatusDisplay KitchenDisplay => Order.Status is OrderStatus.Draft or OrderStatus.Cancelled
        ? StatusPresentation.For(Order.Status)
        : StatusPresentation.ForOrderKitchen(Order.KitchenStatus, Order.OrderType);

    public StatusDisplay PaymentDisplay => StatusPresentation.For(Order.PaymentState);

    public bool ShowPayment => Order.Status is not (OrderStatus.Draft or OrderStatus.Cancelled);

    public StatusDisplay FulfillmentDisplay => StatusPresentation.For(Order.FulfillmentState, Order.OrderType);

    // "2 of 3 ready" when only part of the order waits at the pass.
    public string KitchenProgressText => Order.TicketCount > 1 && Order.OpenTicketCount > 0
        ? $"{Order.TicketCount - Order.OpenTicketCount + Order.ReadyTicketCount} of {Order.TicketCount} KOTs ready or out"
        : string.Empty;

    // Who the order is for: the customer of a takeaway or delivery, the seats of a dine-in.
    public string CustomerText => Order.OrderType == OrderType.DineIn
        ? Order.SeatingLabel ?? Order.TableCode
        : string.Join(" · ", new[] { Order.CustomerName, Order.CustomerPhone }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public bool HasCustomer => CustomerText.Length > 0;

    // The Orders grid's TABLE / CUSTOMER column: the seats and waiter of a dine-in, the customer of a takeaway or delivery (its "TA-"/"DL-"
    // code only repeats the order number, and the channel has its own badge).
    public string CustomerOrWaiterText => CustomerText.Length > 0 ? $"{CustomerText} · {Order.WaiterName}" : Order.WaiterName;

    // Elapsed while active; the close time once the order is in History.
    public string TimeColumnText => ClosedText.Length > 0 && Order.Status is OrderStatus.Completed or OrderStatus.Cancelled ? ClosedText : ElapsedText;

    public string BalanceText => Order.BalanceDue > 0 ? $"{Money.Format(Order.BalanceDue)} due" : string.Empty;

    public bool HasBalance => Order.BalanceDue > 0;

    // Today's closes show the time only; older ones the day too.
    public string ClosedText => Order.ClosedAtUtc?.ToLocalTime() is { } closed
        ? closed.ToString(closed.Date == DateTime.Today ? "HH:mm" : "dd MMM HH:mm", CultureInfo.CurrentCulture)
        : string.Empty;

    public string CreatedText => Order.CreatedAtUtc.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);

    public string ItemCountText => Plural.Count(Order.ItemCount, "item");

    public string GuestsText => Plural.Count(Order.GuestCount, "guest");

    public OrderType OrderType => Order.OrderType;

    public bool IsTakeaway => Order.OrderType == OrderType.Takeaway;

    public bool IsDelivery => Order.OrderType == OrderType.Delivery;

    public string ChannelText => Order.OrderType switch
    {
        OrderType.Takeaway => "Takeaway",
        OrderType.Delivery => "Delivery",
        _ => "Dine-In",
    };

    /// <summary>A row of either list: what the guest pays (the bill once there is one) and the time since it was sent.</summary>
    public static OrderRow Create(OrderSummaryDto order, DateTime nowUtc) =>
        new(order, ActiveOrderQueries.Elapsed(ActiveOrderQueries.Since(order), nowUtc), Money.Format(order.DisplayTotal));
}

public abstract partial class OrderListViewModelBase : ViewModelBase, INavigationAware, IRefreshable, IDisposable
{
    public const int HistoryPageSize = 50;

    private readonly IOrdersApi _ordersApi;
    private readonly IRealtimeClient _realtime;
    private readonly INavigationService _navigation;
    private readonly IBillingApi? _billingApi;
    private readonly IKitchenApi? _kitchenApi;
    private readonly INotificationService? _notifications;
    private readonly List<IDisposable> _subscriptions = new();
    private List<OrderSummaryDto> _loaded = new();
    private RefreshCoordinator? _liveRefresh;
    private int _refreshing;

    protected OrderListViewModelBase(IOrdersApi ordersApi, IRealtimeClient realtime, INavigationService navigation, IAuthSession session, IBillingApi? billingApi = null,
        IKitchenApi? kitchenApi = null, INotificationService? notifications = null)
    {
        _ordersApi = ordersApi;
        _realtime = realtime;
        _navigation = navigation;
        _billingApi = billingApi;
        _kitchenApi = kitchenApi;
        _notifications = notifications;
        Session = session;
        var roles = session.User?.Roles ?? Array.Empty<string>();
        CanTakePayment = roles.Any(r => r is Roles.Cashier or Roles.Manager or Roles.Admin);
        CanOpenTables = roles.Any(r => r is Roles.Waiter or Roles.Cashier or Roles.Manager or Roles.Admin);
        CanHandOver = session.User?.Permissions.Contains(Permissions.KitchenHandover) == true;
        _selectedScope = Scopes[0];
        ChannelFilters.Add(new OrderChannelFilter(null, "All", 0));
        _selectedChannelFilter = ChannelFilters[0];
    }

    public ObservableCollection<OrderRow> Rows { get; } = new();

    public IReadOnlyList<OrderScopeOption> Scopes => OrderListActions.Scopes;

    public ObservableCollection<OrderChannelFilter> ChannelFilters { get; } = new();

    public bool CanOpenTables { get; }

    public bool CanTakePayment { get; }

    public bool CanHandOver { get; }

    public abstract string EmptyText { get; }

    public string EmptyTitle => IsHistory ? "No completed orders" : "No active orders";

    public string CurrentEmptyText => IsHistory ? "Completed and cancelled orders appear here. Try another channel or clear the search." : EmptyText;

    public bool IsHistory => SelectedScope?.Scope == OrderListScope.History;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHistory), nameof(EmptyTitle), nameof(CurrentEmptyText))]
    private OrderScopeOption? _selectedScope;

    [ObservableProperty]
    private OrderChannelFilter? _selectedChannelFilter;

    [ObservableProperty]
    private string _search = string.Empty;

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviousPage), nameof(PageText))]
    private int _page = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNextPage), nameof(PageText))]
    private int _totalCount;

    public bool HasPreviousPage => IsHistory && Page > 1;

    public bool HasNextPage => IsHistory && Page * HistoryPageSize < TotalCount;

    public string PageText => IsHistory && TotalCount > HistoryPageSize ? $"Page {Page} of {(TotalCount + HistoryPageSize - 1) / HistoryPageSize}" : string.Empty;

    protected IAuthSession Session { get; }

    // My Orders asks the server for this user's history only; Orders asks for everyone's.
    protected abstract bool MineOnly { get; }

    public async Task OnNavigatedToAsync(object? parameter)
    {
        foreach (var eventName in OrderListActions.RefreshEvents)
        {
            _subscriptions.Add(_realtime.Subscribe<RealtimeNotice>(eventName, _ => ScheduleRefresh()));
        }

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
        _liveRefresh?.Dispose();
        _liveRefresh = null;
    }

    private void ScheduleRefresh()
    {
        _liveRefresh ??= new RefreshCoordinator(RefreshAsync);
        _ = _liveRefresh.Request();
    }

    partial void OnSelectedScopeChanged(OrderScopeOption? value)
    {
        Page = 1;
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        _ = RefreshAsync();
    }

    partial void OnSelectedChannelFilterChanged(OrderChannelFilter? value)
    {
        if (!_rebuilding)
        {
            if (IsHistory)
            {
                Page = 1;
                _ = RefreshAsync();
            }
            else
            {
                ApplyRows();
            }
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
            ApplyRows();
        }
    }

    private bool _rebuilding;

    public async Task RefreshAsync()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            // A scope, page or filter change during a load runs once more afterwards instead of being lost.
            _refreshAgain = true;
            return;
        }

        IsBusy = true;
        try
        {
            if (IsHistory)
            {
                var page = await _ordersApi.ListAsync(new OrderQuery
                {
                    Scope = OrderListScope.History,
                    Mine = MineOnly ? true : null,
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
                _loaded = page.Data.Items.ToList();
                TotalCount = page.Data.TotalCount;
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
                _loaded = result.Data.Where(Include).ToList();
                TotalCount = _loaded.Count;
            }

            RebuildChannelFilters();
            ApplyRows();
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

    private void RebuildChannelFilters()
    {
        var current = SelectedChannelFilter?.Channel;
        _rebuilding = true;
        try
        {
            ChannelFilters.Clear();
            var counts = !IsHistory;
            ChannelFilters.Add(new OrderChannelFilter(null, "All", counts ? _loaded.Count : 0));
            ChannelFilters.Add(new OrderChannelFilter(OrderType.DineIn, "Dine-In", counts ? _loaded.Count(o => o.OrderType == OrderType.DineIn) : 0));
            ChannelFilters.Add(new OrderChannelFilter(OrderType.Takeaway, "Takeaway", counts ? _loaded.Count(o => o.OrderType == OrderType.Takeaway) : 0));
            ChannelFilters.Add(new OrderChannelFilter(OrderType.Delivery, "Delivery", counts ? _loaded.Count(o => o.OrderType == OrderType.Delivery) : 0));
            SelectedChannelFilter = ChannelFilters.FirstOrDefault(f => f.Channel == current) ?? ChannelFilters[0];
        }
        finally
        {
            _rebuilding = false;
        }
    }

    private void ApplyRows()
    {
        var now = DateTime.UtcNow;
        var channel = SelectedChannelFilter?.Channel;
        var visible = IsHistory
            ? _loaded
            : _loaded.Where(o => (channel is null || o.OrderType == channel) && Matches(o, Search)).ToList();
        Rows.Clear();
        foreach (var order in visible)
        {
            Rows.Add(OrderRow.Create(order, now) with
            {
                CanBill = !IsHistory && CanTakePayment && _billingApi is not null && OrderListActions.MayBill(order),
                CanHandOver = !IsHistory && CanHandOver && _kitchenApi is not null && OrderListActions.MayHandOver(order),
                CanViewReceipt = CanTakePayment && OrderListActions.HasReceipt(order),
            });
        }

        IsEmpty = Rows.Count == 0;
        SummaryText = IsHistory
            ? Plural.Count(TotalCount, "completed order")
            : visible.Count == _loaded.Count
                ? Plural.Count(_loaded.Count, "active order")
                : $"{visible.Count} of {Plural.Count(_loaded.Count, "active order")}";
    }

    // Order number, table, customer name or phone (case-insensitive); blank matches everything.
    private static bool Matches(OrderSummaryDto order, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        var text = search.Trim().TrimStart('#');
        return ActiveOrderQueries.Matches(order, text)
            || (order.CustomerName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
            || (order.CustomerPhone?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    protected abstract bool Include(OrderSummaryDto order);

    [RelayCommand]
    private Task RefreshListAsync() => RefreshAsync();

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
            // UAT-05: takeaway or delivery. View opens the same order in the builder (what is ordered, the customer, Add items); it used to
            // request the bill straight away, so the order could never be continued from here. Bill is its own button.
            if (CanOpenTables && OrderNavigation.CanContinue(row.Order.Status))
            {
                await OrderNavigation.ContinueAsync(_navigation, row.Order);
            }
            else if (row.CanViewReceipt)
            {
                await OrderListActions.OpenReceiptAsync(row.Order, _navigation);
            }

            return;
        }

        if (CanOpenTables && OrderStateIsOpen(row.Order))
        {
            await _navigation.NavigateToAsync(ModuleRegistry.Tables, row.Order.TableId);
        }
        else if (row.CanViewReceipt)
        {
            await OrderListActions.OpenReceiptAsync(row.Order, _navigation);
        }
    }

    private static bool OrderStateIsOpen(OrderSummaryDto order) => order.Status is not (OrderStatus.Completed or OrderStatus.Cancelled);

    // The counter takes a takeaway or delivery to its bill, only when asked.
    [RelayCommand]
    private async Task BillAsync(OrderRow? row)
    {
        if (row is { CanBill: true })
        {
            ErrorMessage = await TablelessOrders.OpenAsync(row.Order, _navigation, _ordersApi, _billingApi, CanTakePayment);
        }
    }

    // Client UAT 2026-12-09: the Ready food of a takeaway or delivery is handed over from the list (cashier / manager).
    [RelayCommand]
    private async Task HandOverAsync(OrderRow? row)
    {
        if (row is not { CanHandOver: true } || _kitchenApi is null)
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
    private Task ReceiptAsync(OrderRow? row) =>
        row is { CanViewReceipt: true } ? OrderListActions.OpenReceiptAsync(row.Order, _navigation) : Task.CompletedTask;

    // Any event payload: the list is simply reloaded.
    private sealed record RealtimeNotice;
}

public sealed class MyOrdersViewModel : OrderListViewModelBase
{
    public MyOrdersViewModel(IOrdersApi ordersApi, IRealtimeClient realtime, INavigationService navigation, IAuthSession session, IBillingApi? billingApi = null,
        IKitchenApi? kitchenApi = null, INotificationService? notifications = null)
        : base(ordersApi, realtime, navigation, session, billingApi, kitchenApi, notifications)
    {
    }

    public override string EmptyText => "You have no open orders. Open a table to start one.";

    protected override bool MineOnly => true;

    protected override bool Include(OrderSummaryDto order) => order.WaiterId == Session.User?.Id;
}
