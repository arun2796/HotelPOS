using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Billing;

public sealed partial class BillQueueItemViewModel : ObservableObject
{
    public BillQueueItemViewModel(BillSummaryDto bill, string thisDevice)
    {
        Bill = bill;
        IsMine = bill.ClaimedByDevice is { } device && string.Equals(device, thisDevice, StringComparison.OrdinalIgnoreCase);
    }

    public BillSummaryDto Bill { get; }

    public int Id => Bill.Id;

    public bool IsMine { get; }

    public string TableCode => Bill.TableCode;

    public string OrderText => $"Order #{Bill.OrderNumber} · {Bill.WaiterName}";

    public string TotalText => Money.Format(Bill.GrandTotal);

    public OrderType OrderType => Bill.OrderType;

    public bool IsNonDineIn => Bill.OrderType != OrderType.DineIn;

    public string ChannelBadge => Bill.OrderType switch
    {
        OrderType.Takeaway => "Takeaway",
        OrderType.Delivery => "Delivery",
        _ => string.Empty
    };

    public string StatusText => Bill.Status == BillStatus.Finalized
        ? Bill.PaidAmount > 0 ? $"Part paid · {Money.Format(Bill.GrandTotal - Bill.PaidAmount)} due" : $"Invoice {Bill.InvoiceNumber}"
        : "Waiting";

    // Phase 21.3 card: badge, "#1019", waiter, what is still due (the total until something is paid).
    public StatusDisplay Display => DisplayFor(Bill.Status, Bill.PaidAmount);

    public string OrderNumberText => $"#{Bill.OrderNumber}";

    // Screen readers and UI Automation name a list row by ToString(); without this they read the class name.
    public override string ToString() => $"{OrderNumberText} · {TableCode} · {StatusText} · {TotalText}";

    // fa/desk queue card (owner reference cashier-workspace.png): "#1009 · T06", "Dine In · Arun", the time the bill was asked for, the total.
    // A takeaway / delivery "table" code repeats the order number (TA-1011), so those cards show the number alone; the channel says the rest.
    public string IdentityText => Bill.OrderType == OrderType.DineIn && !string.IsNullOrWhiteSpace(Bill.TableCode)
        ? $"#{Bill.OrderNumber} · {Bill.TableCode}{(string.IsNullOrEmpty(Bill.BillLetter) ? string.Empty : " " + Bill.BillLetter)}"
        : $"#{Bill.OrderNumber}";

    public string ChannelText => Bill.OrderType switch
    {
        OrderType.Takeaway => "Takeaway",
        OrderType.Delivery => "Delivery",
        _ => "Dine In",
    };

    public string SubtitleText => string.IsNullOrWhiteSpace(Bill.WaiterName) ? ChannelText : $"{ChannelText} · {Bill.WaiterName}";

    public string TimeText => Bill.RequestedAtUtc == default
        ? string.Empty
        : Bill.RequestedAtUtc.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

    public string WaiterName => Bill.WaiterName;

    public string DueText => Bill.Status is BillStatus.Settled or BillStatus.Voided || Bill.PaidAmount <= 0
        ? Money.Format(Bill.GrandTotal)
        : $"{Money.Format(Bill.GrandTotal - Bill.PaidAmount)} due";

    /// <summary>The queue's words for a bill: Waiting (open) · Invoiced · Partly paid · Paid · Voided; tones from the shared status map.</summary>
    public static StatusDisplay DisplayFor(BillStatus status, decimal paidAmount) => status switch
    {
        BillStatus.Open => new StatusDisplay("Waiting", StatusTone.Info, "clock"),
        BillStatus.Finalized when paidAmount > 0 => new StatusDisplay("Partly paid", StatusTone.Billing, "clock"),
        BillStatus.Finalized => new StatusDisplay("Invoiced", StatusTone.Billing, "receipt"),
        _ => StatusPresentation.For(status),
    };

    public string? ClaimBadge => Bill.ClaimedByDevice ?? Bill.ClaimedByUser;

    public bool IsClaimed => ClaimBadge is not null;

    public bool IsClaimedByOther => IsClaimed && !IsMine;

    // BIL-012: only a waiting (not yet finalized), unpaid bill that no other counter holds can be ticked for combining.
    public bool CanMark => Bill.Status == BillStatus.Open && Bill.PaidAmount <= 0 && !IsClaimedByOther;

    // The "Combine" tick only appears when there is something to combine with: at least one other waiting bill that can be ticked.
    public bool ShowMark => CanMark && HasCombinePartner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMark))]
    private bool _hasCombinePartner;

    [ObservableProperty]
    private bool _isMarked;

    [ObservableProperty]
    private string _waitingText = string.Empty;

    public void Tick(DateTime nowUtc)
    {
        var minutes = Math.Max(0, (int)(nowUtc - Bill.RequestedAtUtc).TotalMinutes);
        WaitingText = minutes < 1 ? "just now" : minutes >= 2 * 24 * 60
            ? string.Create(CultureInfo.CurrentCulture, $"{minutes / 1440} d {minutes % 1440 / 60} h")
            : HotelPOS.Desktop.Modules.Orders.ActiveOrderQueries.Elapsed(Bill.RequestedAtUtc, nowUtc);
    }
}

public sealed partial class BillingQueueViewModel : ViewModelBase, INavigationAware, ISafetyPolled, IDisposable
{
    private readonly IBillingApi _billingApi;
    private readonly IRealtimeClient _realtime;
    private readonly INavigationService _navigation;
    private readonly IClientSettingsService _settings;
    private readonly INotificationService _notifications;
    private readonly List<IDisposable> _subscriptions = new();
    private CancellationTokenSource? _timer;

    public BillingQueueViewModel(
        IBillingApi billingApi,
        IRealtimeClient realtime,
        INavigationService navigation,
        IClientSettingsService settings,
        INotificationService notifications)
    {
        _billingApi = billingApi;
        _realtime = realtime;
        _navigation = navigation;
        _settings = settings;
        _notifications = notifications;
    }

    public ObservableCollection<BillQueueItemViewModel> Bills { get; } = new();

    public bool IsEmpty => Bills.Count == 0 && ErrorMessage is null;

    public string Header => Bills.Count == 1 ? "1 bill waiting" : $"{Bills.Count} bills waiting";

    public async Task OnNavigatedToAsync(object? parameter)
    {
        _subscriptions.Add(_realtime.Subscribe<BillRequestedEvent>(HubEvents.BillRequested, notice => ScheduleRefresh()));
        _subscriptions.Add(_realtime.Subscribe<BillUpdatedEvent>(HubEvents.BillUpdated, notice => ScheduleRefresh()));
        _subscriptions.Add(_realtime.Subscribe<PaymentCompletedEvent>(HubEvents.PaymentCompleted, e => Remove(e.BillId)));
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
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
        _liveRefresh?.Dispose();
        _liveRefresh = null;
    }

    // PERF: a bill request raises BillRequested and BillUpdated together; one coalesced, single-flight reload (250 ms) instead of
    // two overlapping full reloads that each clear and rebuild the list.
    private RefreshCoordinator? _liveRefresh;

    private void ScheduleRefresh()
    {
        _liveRefresh ??= new RefreshCoordinator(RefreshAsync);
        _ = _liveRefresh.Request();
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
        Bills.Clear();
        foreach (var bill in result.Data.OrderBy(b => b.RequestedAtUtc))
        {
            var item = new BillQueueItemViewModel(bill, _settings.Current.DeviceName);
            item.Tick(now);
            Bills.Add(item);
        }

        Notify();
    }

    public void Remove(int billId)
    {
        if (Bills.FirstOrDefault(b => b.Id == billId) is { } item)
        {
            Bills.Remove(item);
            Notify();
        }
    }

    [RelayCommand]
    private Task RefreshListAsync() => RefreshAsync();

    [RelayCommand]
    private async Task OpenAsync(BillQueueItemViewModel? item)
    {
        if (item is null || IsBusy)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var claim = await _billingApi.ClaimAsync(item.Id);
            if (claim.Success || claim.HasError(ErrorCodes.BillClaimed))
            {
                // A bill held elsewhere still opens, read-only, so the cashier can see who has it.
                await _navigation.NavigateToPageAsync<BillDetailViewModel>(item.Id);
                return;
            }

            _notifications.Error(ApiFailures.Describe(claim), claim.CorrelationId);
            await RefreshAsync();
        });
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Header));
    }

    private async Task RunTimerAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        var ticks = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                foreach (var bill in Bills)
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
}
