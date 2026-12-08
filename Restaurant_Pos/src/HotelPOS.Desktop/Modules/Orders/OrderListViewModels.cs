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

public sealed record OrderRow(OrderSummaryDto Order, string ElapsedText, string TotalText)
{
    public string Title => $"#{Order.OrderNumber} · {Order.TableCode}";

    public string StatusText => StatusLabels.For(Order.Status);

    public bool IsDraft => Order.Status == OrderStatus.Draft;

    public string ActionText => IsDraft ? "Resume" : "View";

    // UAT-05: set by the list for a takeaway or delivery when the user takes payments: a Bill button beside the card.
    public bool CanBill { get; init; }

    public bool IsReady => Order.Status == OrderStatus.Ready;

    public string Detail => $"{Order.ItemCount} items · {Order.GuestCount} guests · {Order.WaiterName}";

    /// <summary>Badge for a status column (Phase 21): label, tone and icon from the single status map.</summary>
    public StatusDisplay Display => StatusPresentation.For(Order.Status);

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
}

public abstract partial class OrderListViewModelBase : ViewModelBase, INavigationAware, IRefreshable, IDisposable
{
    private readonly IOrdersApi _ordersApi;
    private readonly IRealtimeClient _realtime;
    private readonly INavigationService _navigation;
    private readonly IBillingApi? _billingApi;
    private readonly List<IDisposable> _subscriptions = new();
    private int _refreshing;

    protected OrderListViewModelBase(IOrdersApi ordersApi, IRealtimeClient realtime, INavigationService navigation, IAuthSession session, IBillingApi? billingApi = null)
    {
        _ordersApi = ordersApi;
        _realtime = realtime;
        _navigation = navigation;
        _billingApi = billingApi;
        Session = session;
        var roles = session.User?.Roles ?? Array.Empty<string>();
        CanTakePayment = roles.Any(r => r is Roles.Cashier or Roles.Manager or Roles.Admin);
        CanOpenTables = roles.Any(r => r is Roles.Waiter or Roles.Cashier or Roles.Manager or Roles.Admin);
    }

    public ObservableCollection<OrderRow> Rows { get; } = new();

    public bool CanOpenTables { get; }

    public bool CanTakePayment { get; }

    public abstract string EmptyText { get; }

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    protected IAuthSession Session { get; }

    public async Task OnNavigatedToAsync(object? parameter)
    {
        foreach (var eventName in new[] { HubEvents.OrderCreated, HubEvents.OrderUpdated, HubEvents.OrderCancelled, HubEvents.TableStatusChanged })
        {
            _subscriptions.Add(_realtime.Subscribe<RealtimeNotice>(eventName, notice => _ = RefreshAsync()));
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
            var now = DateTime.UtcNow;
            Rows.Clear();
            foreach (var order in result.Data.Where(Include))
            {
                Rows.Add(new OrderRow(order, ActiveOrderQueries.Elapsed(ActiveOrderQueries.Since(order), now), Money.Format(order.ApproxTotal))
                {
                    CanBill = CanTakePayment && _billingApi is not null && order.TableId is null && order.Status != OrderStatus.Draft,
                });
            }

            IsEmpty = Rows.Count == 0;
            SummaryText = $"{Rows.Count} active order{(Rows.Count == 1 ? string.Empty : "s")}";
        }
        finally
        {
            IsBusy = false;
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    protected abstract bool Include(OrderSummaryDto order);

    [RelayCommand]
    private Task RefreshListAsync() => RefreshAsync();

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

            return;
        }

        if (CanOpenTables)
        {
            await _navigation.NavigateToAsync(ModuleRegistry.Tables, row.Order.TableId);
        }
    }

    // The counter takes a takeaway or delivery to its bill, only when asked.
    [RelayCommand]
    private async Task BillAsync(OrderRow? row)
    {
        if (row is { CanBill: true })
        {
            ErrorMessage = await TablelessOrders.OpenAsync(row.Order, _navigation, _ordersApi, _billingApi, CanTakePayment);
        }
    }

    // Any event payload: the list is simply reloaded.
    private sealed record RealtimeNotice;
}

public sealed class MyOrdersViewModel : OrderListViewModelBase
{
    public MyOrdersViewModel(IOrdersApi ordersApi, IRealtimeClient realtime, INavigationService navigation, IAuthSession session, IBillingApi? billingApi = null)
        : base(ordersApi, realtime, navigation, session, billingApi)
    {
    }

    public override string EmptyText => "You have no open orders. Open a table to start one.";

    protected override bool Include(OrderSummaryDto order) => order.WaiterId == Session.User?.Id;
}
