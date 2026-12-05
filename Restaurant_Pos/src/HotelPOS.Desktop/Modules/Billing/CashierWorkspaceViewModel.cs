using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Desktop.Modules.Billing;

/// <summary>Queue chips. Waiting = open bills, Invoiced = finalized and unpaid, Partly paid = finalized with a payment, Paid = today's closed bills.</summary>
public enum QueueFilter
{
    All,
    Waiting,
    Invoiced,
    PartlyPaid,
    Paid,

    // Phase 9 (BIL-011): lists that are not bills. Active = sent orders without a bill, Held = kept drafts, Pickups = counter food ready to hand over.
    Active,
    Held,
    Pickups,

    // Phase 14 leftovers: the Refunds and Shift tabs of the workspace (formerly navigation buttons). Refunds = settled bills that have a refund on them
    // (a bill list, same detail pane as Paid); Shift = rows with the shift actions (a row list).
    Refunds,
    Shift,
}

public sealed partial class QueueFilterChip : ObservableObject
{
    public QueueFilterChip(QueueFilter filter, string label)
    {
        Filter = filter;
        Label = label;
    }

    public QueueFilter Filter { get; }

    public string Label { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCount))]
    private int? _count;

    [ObservableProperty]
    private bool _isSelected;

    public bool HasCount => Count is > 0;
}

public sealed partial class ChannelFilterChip : ObservableObject
{
    public ChannelFilterChip(OrderType? channel, string label)
    {
        Channel = channel;
        Label = label;
    }

    public OrderType? Channel { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
/// Phase 21.3: the cashier's three-pane workspace. Left: the bill queue with search, sort and status chips; centre and
/// right: the selected bill, hosted as the existing <see cref="BillDetailViewModel"/> (its bill, payment, idempotency
/// and permission logic are unchanged; only the surface is new). The detail's "back to the queue" navigation is
/// intercepted so that it clears the selection here instead of leaving the workspace.
/// </summary>
public sealed partial class CashierWorkspaceViewModel : ViewModelBase, INavigationAware, IRefreshable, IDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    private readonly IBillingApi _billingApi;
    private readonly IRealtimeClient _realtime;
    private readonly IClientSettingsService _settings;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigation;
    private readonly IServiceProvider _services;
    private readonly List<IDisposable> _subscriptions = new();
    private List<BillQueueItemViewModel> _pending = new();
    private List<BillQueueItemViewModel>? _closed;
    private CancellationTokenSource? _timer;
    private bool _rebuilding;
    private int _selecting;

    public CashierWorkspaceViewModel(
        IBillingApi billingApi,
        IRealtimeClient realtime,
        IClientSettingsService settings,
        INotificationService notifications,
        INavigationService navigation,
        IServiceProvider services)
    {
        _billingApi = billingApi;
        _realtime = realtime;
        _settings = settings;
        _notifications = notifications;
        _navigation = navigation;
        _services = services;
        var chips = new List<QueueFilterChip>
        {
            new QueueFilterChip(QueueFilter.All, "All"),
            new QueueFilterChip(QueueFilter.Waiting, "Waiting"),
            new QueueFilterChip(QueueFilter.Invoiced, "Invoiced"),
            new QueueFilterChip(QueueFilter.PartlyPaid, "Partly paid"),
            new QueueFilterChip(QueueFilter.Paid, "Paid"),
            new QueueFilterChip(QueueFilter.Active, "Active orders"),
            new QueueFilterChip(QueueFilter.Held, "Held"),
            new QueueFilterChip(QueueFilter.Pickups, "Hand over"),
            new QueueFilterChip(QueueFilter.Refunds, "Refunds"),
        };
        if (CanOpenShift)
        {
            chips.Add(new QueueFilterChip(QueueFilter.Shift, "Shift"));
        }

        Chips = chips;
        Chips[0].IsSelected = true;

        ChannelChips = new[]
        {
            new ChannelFilterChip(null, "All"),
            new ChannelFilterChip(OrderType.DineIn, "Dine-In"),
            new ChannelFilterChip(OrderType.Takeaway, "Takeaway"),
            new ChannelFilterChip(OrderType.Delivery, "Delivery"),
        };
        ChannelChips[0].IsSelected = true;
        PrimaryChips = Chips.Where(c => CommonFilters.Contains(c.Filter)).ToList();
        MoreChips = Chips.Where(c => !CommonFilters.Contains(c.Filter)).ToList();
    }

    // PX-BILLING (audit 5): the queue shows ONE segmented status filter for the states a cashier switches between all day; the other
    // lists (Invoiced, Active orders, Held, Hand over, Refunds, Shift) and the destinations (Tables, Closed bills) sit in a "More" menu.
    private static readonly QueueFilter[] CommonFilters = { QueueFilter.All, QueueFilter.Waiting, QueueFilter.PartlyPaid, QueueFilter.Paid };

    /// <summary>All · Waiting · Partly paid · Paid: the segmented filter above the queue.</summary>
    public IReadOnlyList<QueueFilterChip> PrimaryChips { get; }

    /// <summary>The less frequent lists, in the "More" menu.</summary>
    public IReadOnlyList<QueueFilterChip> MoreChips { get; }

    public bool IsMoreFilter => !CommonFilters.Contains(Filter);

    /// <summary>"More", or the name of the list picked from it so the cashier sees which list is showing.</summary>
    public string MoreLabel => IsMoreFilter ? Chips.First(c => c.Filter == Filter).Label : "More";

    [ObservableProperty]
    private bool _isMoreOpen;

    /// <summary>The channel drop-down: 0 = all channels, then Dine-in, Takeaway, Delivery (ChannelChips order).</summary>
    public int ChannelIndex
    {
        get => Math.Max(0, ChannelChips.ToList().FindIndex(c => c.Channel == ChannelFilter));
        set
        {
            if (value >= 0 && value < ChannelChips.Count && ChannelChips[value].Channel != ChannelFilter)
            {
                SelectChannelFilter(ChannelChips[value].Channel);
            }
        }
    }

    /// <summary>The bills that match the chip, the search and the sort.</summary>
    public ObservableCollection<BillQueueItemViewModel> Bills { get; } = new();

    public IReadOnlyList<QueueFilterChip> Chips { get; }

    public IReadOnlyList<ChannelFilterChip> ChannelChips { get; }

    [ObservableProperty]
    private OrderType? _channelFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaidFilter), nameof(EmptyTitle), nameof(EmptyMessage), nameof(IsRowFilter), nameof(ShowBillList), nameof(ShowSort), nameof(IsEmpty))]
    private QueueFilter _filter;

    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>0 = oldest request first (the default: nobody waits longer than needed), 1 = highest amount first.</summary>
    [ObservableProperty]
    private int _sortIndex;

    [ObservableProperty]
    private BillQueueItemViewModel? _selectedBill;

    /// <summary>The open bill, or null while nothing is selected. Created per selection so each bill starts clean.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private BillDetailViewModel? _detail;

    public bool HasSelection => Detail is not null;

    public bool IsPaidFilter => Filter == QueueFilter.Paid;

    /// <summary>Paid or Refunds: the lists that read the settled bills of the day.</summary>
    public bool IsClosedFilter => Filter is QueueFilter.Paid or QueueFilter.Refunds;

    public bool SortByAmount => SortIndex == 1;

    public bool IsEmpty => (IsRowFilter ? Rows.Count : Bills.Count) == 0 && ErrorMessage is null;

    public string Header => _pending.Count == 1 ? "1 bill waiting" : $"{_pending.Count} bills waiting";

    public string EmptyTitle => Filter switch
    {
        QueueFilter.Active => "No active orders without a bill",
        QueueFilter.Held => "No held orders",
        QueueFilter.Pickups => "Nothing to hand over",
        QueueFilter.Paid => "No bills paid today",
        QueueFilter.Refunds => "No refunds today",
        QueueFilter.Shift => "No shift actions",
        QueueFilter.All when string.IsNullOrWhiteSpace(SearchText) => "No bills waiting",
        _ => "No matching bills",
    };

    public string EmptyMessage => Filter switch
    {
        QueueFilter.Active => "Orders that were sent to the kitchen and are not billed yet appear here.",
        QueueFilter.Held => "Orders kept for later (not sent to the kitchen) appear here; Resume opens them.",
        QueueFilter.Pickups => "Takeaway and delivery food that is ready for the counter appears here.",
        QueueFilter.Paid => "Settled bills appear here; reprints and refunds are under Closed Bills.",
        QueueFilter.Refunds => "Settled bills that have a refund on them appear here; pick one to see the refund lines or to refund again.",
        QueueFilter.Shift => "The shift controls appear here for a cashier.",
        QueueFilter.All when string.IsNullOrWhiteSpace(SearchText) => "New bill requests from waiters appear here instantly.",
        _ => "Try another chip or clear the search.",
    };

    public async Task OnNavigatedToAsync(object? parameter)
    {
        _subscriptions.Add(_realtime.Subscribe<BillRequestedEvent>(HubEvents.BillRequested, notice => ScheduleRefresh()));
        _subscriptions.Add(_realtime.Subscribe<BillUpdatedEvent>(HubEvents.BillUpdated, notice => ScheduleRefresh()));
        _subscriptions.Add(_realtime.Subscribe<PaymentCompletedEvent>(HubEvents.PaymentCompleted, notice => ScheduleRefresh()));
        _subscriptions.Add(_realtime.Subscribe<KitchenTicketHandedOverEvent>(HubEvents.KitchenTicketHandedOver, notice => ScheduleRefresh()));
        _subscriptions.Add(_realtime.Subscribe<KitchenTicketUncollectedEvent>(HubEvents.KitchenTicketUncollected, notice =>
        {
            RecordKitchenEvent($"Ticket {notice.TicketNumber} for {(string.IsNullOrWhiteSpace(notice.TableCode) ? $"order #{notice.OrderNumber}" : "table " + notice.TableCode)} is ready and uncollected", $"Waiting {notice.WaitingMinutes} min", "Uncollected");
            ScheduleRefresh();
        }));
        // Phase 9 gap (monitoring): the cashier role now hears about new tickets going Ready, recalls, amendments and order changes without waiting for the 60 s refresh.
        _subscriptions.Add(_realtime.Subscribe<KitchenTicketUpdatedEvent>(HubEvents.KitchenTicketUpdated, notice =>
        {
            if (notice.Status == KitchenOrderStatus.Ready)
            {
                RecordKitchenEvent($"Ticket {notice.TicketNumber} is ready", string.IsNullOrWhiteSpace(notice.TableCode) ? string.Empty : "Table " + notice.TableCode, "Ready");
            }

            ScheduleRefresh();
        }));
        _subscriptions.Add(_realtime.Subscribe<KitchenTicketRecalledEvent>(HubEvents.KitchenTicketRecalled, notice =>
        {
            RecordKitchenEvent($"Ticket {notice.TicketNumber} was recalled to the kitchen", notice.Reason, "Recalled");
            ScheduleRefresh();
        }));
        _subscriptions.Add(_realtime.Subscribe<KitchenTicketAmendedEvent>(HubEvents.KitchenTicketAmended, notice =>
        {
            RecordKitchenEvent($"{(notice.Kind == AmendKind.Cancel ? "CANCEL" : "AMEND")} slip {notice.SlipNumber} on ticket {notice.TicketNumber}", string.IsNullOrWhiteSpace(notice.TableCode) ? string.Empty : "Table " + notice.TableCode, "Changed");
            ScheduleRefresh();
        }));
        _subscriptions.Add(_realtime.Subscribe<OrderCreatedEvent>(HubEvents.OrderCreated, notice => ScheduleRefresh()));
        _subscriptions.Add(_realtime.Subscribe<OrderCancelledEvent>(HubEvents.OrderCancelled, notice => ScheduleRefresh()));
        if (ShiftBar is { } shiftBar)
        {
            shiftBar.PropertyChanged += OnShiftBarChanged;
        }

        await RefreshAsync();
        if (parameter is QueueFilter requested)
        {
            // A notification for ready counter food opens the workspace on its Hand over list.
            await SelectFilterAsync(requested);
        }
        else if (parameter is int billId)
        {
            // Opened with a bill (command palette, a notification): select it, loading it even when it is not in the queue.
            await SelectAsync(Bills.FirstOrDefault(b => b.Id == billId) ?? _pending.FirstOrDefault(b => b.Id == billId), billId);
        }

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

        if (ShiftBar is { } shiftBar)
        {
            shiftBar.PropertyChanged -= OnShiftBarChanged;
        }

        _subscriptions.Clear();
        _timer?.Cancel();
        _liveRefresh?.Dispose();
        _liveRefresh = null;
        _timer?.Dispose();
        _timer = null;
        Detail?.Dispose();
        Detail = null;
    }

    public async Task RefreshAsync()
    {
        var result = await _billingApi.GetPendingAsync();
        if (!result.Success || result.Data is null)
        {
            ErrorMessage = result.IsConnectionFailure ? "Connection unavailable. Bills will refresh when the server is back." : result.Message;
            Notify();
            return;
        }

        ErrorMessage = null;
        var now = DateTime.UtcNow;
        _pending = result.Data.Select(bill =>
        {
            var item = new BillQueueItemViewModel(bill, _settings.Current.DeviceName);
            item.Tick(now);
            WireMark(item);
            return item;
        }).ToList();
        PruneMarks();

        if (_closed is not null || IsClosedFilter)
        {
            await LoadClosedAsync();
        }

        await LoadExtrasAsync();
        Rebuild();
    }

    private async Task LoadClosedAsync()
    {
        var closed = await _billingApi.GetClosedAsync(null, null);
        if (closed.Success && closed.Data is not null)
        {
            var now = DateTime.UtcNow;
            _closed = closed.Data.Select(bill =>
            {
                var item = new BillQueueItemViewModel(bill, _settings.Current.DeviceName);
                item.Tick(now);
                return item;
            }).ToList();
        }
        else if (IsClosedFilter)
        {
            ErrorMessage = closed.IsConnectionFailure ? "Connection unavailable." : closed.Message;
        }
    }

    [RelayCommand]
    private async Task SelectFilterAsync(QueueFilter filter)
    {
        IsMoreOpen = false;
        Filter = filter;
        if (filter is QueueFilter.Paid or QueueFilter.Refunds && _closed is null)
        {
            await LoadClosedAsync();
        }

        Rebuild();
    }

    [RelayCommand]
    private Task RefreshListAsync() => RefreshAsync();

    [RelayCommand]
    private void SelectChannelFilter(OrderType? channel)
    {
        ChannelFilter = channel;
        Rebuild();
    }

    partial void OnChannelFilterChanged(OrderType? value)
    {
        foreach (var chip in ChannelChips)
        {
            chip.IsSelected = chip.Channel == value;
        }

        OnPropertyChanged(nameof(ChannelIndex));
    }

    partial void OnFilterChanged(QueueFilter value)
    {
        foreach (var chip in Chips)
        {
            chip.IsSelected = chip.Filter == value;
        }

        OnPropertyChanged(nameof(IsMoreFilter));
        OnPropertyChanged(nameof(MoreLabel));
    }

    partial void OnSearchTextChanged(string value) => Rebuild();

    partial void OnSortIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SortByAmount));
        Rebuild();
    }

    partial void OnSelectedBillChanged(BillQueueItemViewModel? value)
    {
        if (!_rebuilding && _selecting == 0)
        {
            _ = SelectAsync(value);
        }
    }

    /// <summary>
    /// Opens a bill in the centre and payment columns: a pending bill is claimed first (one held elsewhere still opens,
    /// read-only, so the cashier sees who has it); a closed bill is only shown. Null clears the selection and releases
    /// the claim.
    /// </summary>
    public async Task SelectAsync(BillQueueItemViewModel? item, int? billId = null)
    {
        var id = item?.Id ?? billId;
        if (id is not null && Detail is { } open && open.Bill?.Id == id)
        {
            return;
        }

        _selecting++;
        try
        {
            SelectedBill = item;
            await CloseDetailAsync(releaseClaim: true);
            if (id is not { } target)
            {
                return;
            }

            var closed = item?.Bill.Status is BillStatus.Settled or BillStatus.Voided;
            if (!closed)
            {
                var claim = await _billingApi.ClaimAsync(target);
                if (!claim.Success && !claim.HasError(ErrorCodes.BillClaimed))
                {
                    _notifications.Error(ApiFailures.Describe(claim), claim.CorrelationId);
                    SelectedBill = null;
                    await RefreshAsync();
                    return;
                }
            }

            var detail = ActivatorUtilities.CreateInstance<BillDetailViewModel>(_services, new WorkspaceNavigation(this, _navigation));
            Detail = detail;
            await detail.OnNavigatedToAsync(target);
        }
        finally
        {
            _selecting--;
        }
    }

    [RelayCommand]
    private Task ClearSelectionAsync() => SelectAsync(null);

    // The detail asked to go back to the queue (Esc, Next bill, after a reopen or void): clear the selection here.
    private async Task OnDetailClosedAsync()
    {
        _selecting++;
        try
        {
            SelectedBill = null;
            await CloseDetailAsync(releaseClaim: false);
        }
        finally
        {
            _selecting--;
        }

        await RefreshAsync();
    }

    private async Task CloseDetailAsync(bool releaseClaim)
    {
        var previous = Detail;
        if (previous is null)
        {
            return;
        }

        Detail = null;
        previous.OnNavigatedFrom();
        if (releaseClaim && previous.Bill is { IsClaimedByMe: true, Status: BillStatus.Open or BillStatus.Finalized } bill)
        {
            await _billingApi.ReleaseAsync(bill.Id);
        }
    }

    private void Rebuild()
    {
        if (IsRowFilter)
        {
            // Phase 9: the order and pickup lists are not bills; the bill queue is left as it was.
            RebuildRows();
            Notify();
            return;
        }

        var source = Filter switch
        {
            QueueFilter.Paid => _closed ?? new List<BillQueueItemViewModel>(),
            QueueFilter.Refunds => (_closed ?? new List<BillQueueItemViewModel>()).Where(b => b.Bill.RefundedAmount > 0),
            QueueFilter.Waiting => _pending.Where(b => b.Bill.Status == BillStatus.Open),
            QueueFilter.Invoiced => _pending.Where(b => b.Bill.Status == BillStatus.Finalized && b.Bill.PaidAmount <= 0),
            QueueFilter.PartlyPaid => _pending.Where(b => b.Bill.Status == BillStatus.Finalized && b.Bill.PaidAmount > 0),
            _ => _pending,
        };

        if (ChannelFilter is { } channel)
        {
            source = source.Where(b => b.Bill.OrderType == channel);
        }

        var search = SearchText.Trim();
        if (search.Length > 0)
        {
            source = source.Where(b => Matches(b.Bill, search));
        }

        var ordered = IsClosedFilter
            ? source.OrderByDescending(b => b.Bill.SettledAtUtc ?? b.Bill.VoidedAtUtc ?? b.Bill.RequestedAtUtc)
            : SortByAmount
                ? source.OrderByDescending(b => b.Bill.GrandTotal - b.Bill.PaidAmount).ThenBy(b => b.Bill.RequestedAtUtc)
                : source.OrderBy(b => b.Bill.RequestedAtUtc);

        var keep = SelectedBill?.Id ?? Detail?.Bill?.Id;
        _rebuilding = true;
        try
        {
            Bills.Clear();
            foreach (var bill in ordered)
            {
                Bills.Add(bill);
            }

            SelectedBill = Bills.FirstOrDefault(b => b.Id == keep);
        }
        finally
        {
            _rebuilding = false;
        }

        Chips[1].Count = _pending.Count(b => b.Bill.Status == BillStatus.Open);
        Chips[2].Count = _pending.Count(b => b.Bill.Status == BillStatus.Finalized && b.Bill.PaidAmount <= 0);
        Chips[3].Count = _pending.Count(b => b.Bill.Status == BillStatus.Finalized && b.Bill.PaidAmount > 0);
        Chips[4].Count = _closed?.Count;
        Chips.First(c => c.Filter == QueueFilter.Refunds).Count = _closed?.Count(b => b.Bill.RefundedAmount > 0);
        UpdateExtraCounts();
        Notify();
    }

    // Order number, table, bill number, invoice number or waiter; "t5" matches T05 the way the palette does.
    private static bool Matches(BillSummaryDto bill, string search)
    {
        var compact = search.Replace(" ", string.Empty, StringComparison.Ordinal).TrimStart('#');
        if (compact.Length == 0)
        {
            return true;
        }

        // "t5" → T05: only when the search names a table (starts with T), so "000002" cannot hit T02.
        var namesTable = compact[0] is 'T' or 't';
        var table = bill.TableCode.TrimStart('T', 't').TrimStart('0');
        var wanted = compact.TrimStart('T', 't').TrimStart('0');
        return bill.OrderNumber.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(compact, StringComparison.OrdinalIgnoreCase)
            || bill.BillNumber.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(compact, StringComparison.OrdinalIgnoreCase)
            || bill.TableCode.Contains(compact, StringComparison.OrdinalIgnoreCase)
            || (namesTable && wanted.Length > 0 && table.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            || (bill.InvoiceNumber?.Contains(compact, StringComparison.OrdinalIgnoreCase) ?? false)
            || bill.WaiterName.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    private async Task RunTimerAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(Tick);
        var ticks = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                foreach (var bill in _pending)
                {
                    bill.Tick(DateTime.UtcNow);
                }

                if (++ticks % 2 == 0)
                {
                    await RefreshAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// The navigation the hosted <see cref="BillDetailViewModel"/> sees: "back to Billing" clears the selection in the
    /// workspace; everything else goes to the real navigation.
    /// </summary>
    private sealed class WorkspaceNavigation : INavigationService
    {
        private readonly CashierWorkspaceViewModel _owner;
        private readonly INavigationService _inner;

        public WorkspaceNavigation(CashierWorkspaceViewModel owner, INavigationService inner)
        {
            _owner = owner;
            _inner = inner;
        }

        public Task NavigateToAsync(string moduleKey, object? parameter = null) =>
            moduleKey == ModuleRegistry.Billing && parameter is null ? _owner.OnDetailClosedAsync() : _inner.NavigateToAsync(moduleKey, parameter);

        public Task NavigateToPageAsync<TViewModel>(object? parameter = null)
            where TViewModel : class => _inner.NavigateToPageAsync<TViewModel>(parameter);

        public Task GoHomeAsync() => _inner.GoHomeAsync();
    }
}
