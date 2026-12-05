using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Cash;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Desktop.Modules.Billing;

public enum WorkspaceRowKind
{
    ActiveOrder,
    HeldOrder,
    Pickup,
    Shift,
    KitchenEvent,
}

/// <summary>One row of the Active orders, Held or Hand over list of the cashier workspace (BIL-011).</summary>
public sealed class WorkspaceRowViewModel
{
    public WorkspaceRowViewModel(WorkspaceRowKind kind, string title, string subtitle, string detail, string badge, string actionLabel, bool canAct)
    {
        Kind = kind;
        Title = title;
        Subtitle = subtitle;
        Detail = detail;
        Badge = badge;
        ActionLabel = actionLabel;
        CanAct = canAct;
    }

    public WorkspaceRowKind Kind { get; }

    public string Title { get; }

    public string Subtitle { get; }

    public string Detail { get; }

    public string Badge { get; }

    public string ActionLabel { get; }

    public bool CanAct { get; }

    public bool HasBadge => Badge.Length > 0;

    public OrderSummaryDto? Order { get; init; }

    public CounterTicketDto? Ticket { get; init; }

    /// <summary>For <see cref="WorkspaceRowKind.Shift"/> rows: which shift action the button runs (open, close, handover, movement, xreport, drawer).</summary>
    public string? ShiftAction { get; init; }
}

/// <summary>
/// Phase 9 (BIL-009..012, PAY-004): the cashier workspace's extra destinations. Active orders (sent, no bill yet), Held orders (drafts kept
/// on the server), Hand over (takeaway/delivery food that is Ready, Phase 8 handover command), a way to start a new order, and combining
/// unpaid bills. Everything here calls existing commands or the read-only api/cashier/workspace query; no money rule lives here.
/// </summary>
public sealed partial class CashierWorkspaceViewModel
{
    private readonly HashSet<int> _marked = new();
    private CashierWorkspaceDto? _extras;

    public ObservableCollection<WorkspaceRowViewModel> Rows { get; } = new();

    public bool IsRowFilter => Filter is QueueFilter.Active or QueueFilter.Held or QueueFilter.Pickups or QueueFilter.Shift;

    public bool ShowBillList => !IsRowFilter;

    public bool ShowSort => !IsRowFilter && !IsClosedFilter;

    public int MarkedCount => _marked.Count;

    /// <summary>The server combines two to six chosen bills (CombineBillsRequestValidator); the counter enforces the same range.</summary>
    public const int MaxCombineBills = 6;

    /// <summary>Two to six waiting bills of at least two orders are ticked: they can be combined into one.</summary>
    public bool CanCombine => _marked.Count is >= 2 and <= MaxCombineBills && MarkedOrderCount >= 2;

    public string CombineText => _marked.Count == 1 ? "Combine 1 bill" : $"Combine {_marked.Count} bills";

    /// <summary>The combine strip shows as soon as one bill is ticked, so a disabled Combine always says why.</summary>
    public bool ShowCombineBar => _marked.Count > 0;

    /// <summary>Why Combine is disabled (null while it is enabled).</summary>
    public string? CombineHint => _marked.Count switch
    {
        0 => null,
        > MaxCombineBills => $"At most {MaxCombineBills} bills can be combined at once ({_marked.Count} ticked).",
        1 => "Tick one more waiting bill to combine.",
        _ when MarkedOrderCount < 2 => "These are the parts of one split bill. Tick a bill of another order too.",
        _ => null,
    };

    public bool HasCombineHint => CombineHint is not null;

    public bool CanOpenShift => Session?.User?.Permissions.Contains(Permissions.ShiftOperate) == true;

    private IAuthSession? Session => _services.GetService<IAuthSession>();

    private bool CanTakePayment => Session?.User?.Permissions.Contains(Permissions.BillingOperate) ?? true;

    private bool CanHandover => Session?.User is not { } user || user.Permissions.Contains(Permissions.KitchenHandover);

    // ---- destinations: new order, tables, closed bills and refunds, shift ----

    [RelayCommand]
    private Task NewTakeawayAsync() => _navigation.NavigateToAsync(ModuleRegistry.Takeaway);

    // Phase 14 (BD-18): counter sale of items that need no kitchen: pick, send, pay.
    [RelayCommand]
    private Task QuickBillAsync() => _navigation.NavigateToPageAsync<OrderBuilderViewModel>(
        new OrderBuilderContext(null, string.Empty, OrderBuilderMode.NewOrder, 1, OrderType: OrderType.Takeaway, QuickBill: true));

    [RelayCommand]
    private Task OpenTablesAsync() => _navigation.NavigateToAsync(ModuleRegistry.Tables);

    [RelayCommand]
    private Task OpenClosedBillsAsync() => _navigation.NavigateToAsync(ModuleRegistry.ClosedBills);

    [RelayCommand]
    private Task OpenShiftAsync() => _navigation.NavigateToAsync(ModuleRegistry.CashierHome);

    // ---- active / held / hand over lists ----

    private async Task LoadExtrasAsync()
    {
        var api = _services.GetService<ICashierWorkspaceApi>();
        if (api is null)
        {
            return;
        }

        var result = await api.GetAsync();
        if (result.Success && result.Data is not null)
        {
            _extras = result.Data;
        }
        else if (IsRowFilter)
        {
            ErrorMessage = result.IsConnectionFailure ? "Connection unavailable." : result.Message;
        }
    }

    private void RebuildRows()
    {
        var extras = _extras;
        var rows = new List<WorkspaceRowViewModel>();
        if (extras is not null)
        {
            var now = DateTime.UtcNow;
            switch (Filter)
            {
                case QueueFilter.Active:
                    rows.AddRange(extras.ActiveOrders.Where(MatchesOrder).Select(o => OrderRow(WorkspaceRowKind.ActiveOrder, o, now)));
                    break;
                case QueueFilter.Held:
                    rows.AddRange(extras.HeldOrders.Where(MatchesOrder).Select(o => OrderRow(WorkspaceRowKind.HeldOrder, o, now)));
                    break;
                case QueueFilter.Pickups:
                    rows.AddRange(_kitchenEvents);
                    rows.AddRange(extras.CounterTickets.Where(MatchesTicket).Select(t => PickupRow(t, now)));
                    break;
            }
        }

        if (Filter == QueueFilter.Shift)
        {
            rows.AddRange(ShiftRows());
        }

        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }

        UpdateExtraCounts();
    }

    // ---- kitchen events strip (Phase 9 gap: cashier monitoring of the Phase 8 events) ----

    private readonly List<WorkspaceRowViewModel> _kitchenEvents = new();
    private HotelPOS.Contracts.Realtime.RefreshCoordinator? _liveRefresh;

    private void RecordKitchenEvent(string title, string detail, string badge)
    {
        var row = new WorkspaceRowViewModel(WorkspaceRowKind.KitchenEvent, title, detail, DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture), badge, string.Empty, canAct: false);
        _kitchenEvents.Insert(0, row);
        if (_kitchenEvents.Count > 6)
        {
            _kitchenEvents.RemoveRange(6, _kitchenEvents.Count - 6);
        }
    }

    // A burst of events (one order sends several tickets; a bill request sends BillRequested and BillUpdated) becomes one reload.
    // PERF: single-flight with a trailing run and 250 ms coalescing (RefreshCoordinator, as the table map), instead of one full
    // reload (pending + extras, three GETs) per bill event.
    private void ScheduleRefresh()
    {
        _liveRefresh ??= new HotelPOS.Contracts.Realtime.RefreshCoordinator(RefreshAsync);
        _ = _liveRefresh.Request();
    }


    // ---- Shift tab (Phase 14 leftover): the shift controls of the top-bar chip, as rows of the workspace ----

    private ShiftBarViewModel? ShiftBar => _services.GetService<ShiftBarViewModel>();

    private IEnumerable<WorkspaceRowViewModel> ShiftRows()
    {
        if (ShiftBar is not { } bar)
        {
            yield break;
        }

        if (bar.Shift is null)
        {
            yield return new WorkspaceRowViewModel(WorkspaceRowKind.Shift, "No shift open", bar.StatusText, "Cash cannot be taken on this terminal until a shift is open.",
                string.Empty, "Open shift", canAct: true) { ShiftAction = "open" };
            yield break;
        }

        yield return new WorkspaceRowViewModel(WorkspaceRowKind.Shift, bar.ChipText, bar.StatusText, bar.ExpectedText ?? string.Empty,
            "Open", "X report", canAct: true) { ShiftAction = "xreport" };
        yield return new WorkspaceRowViewModel(WorkspaceRowKind.Shift, "Pay in / pay out", "Cash put into or taken out of the drawer", "Needs a reason; counted in the shift's expected cash.",
            string.Empty, "Record", canAct: true) { ShiftAction = "movement" };
        yield return new WorkspaceRowViewModel(WorkspaceRowKind.Shift, "Hand over", "Pass the drawer to the next cashier", "Both cashiers count it.",
            string.Empty, "Hand over", canAct: true) { ShiftAction = "handover" };
        yield return new WorkspaceRowViewModel(WorkspaceRowKind.Shift, "Close shift", "Count the drawer and end this shift", "A variance needs a reason.",
            string.Empty, "Close", canAct: true) { ShiftAction = "close" };
        if (bar.CanOpenDrawer)
        {
            yield return new WorkspaceRowViewModel(WorkspaceRowKind.Shift, "No sale", "Open the drawer without a sale", "The reason is recorded in the audit log.",
                string.Empty, "Open drawer", canAct: true) { ShiftAction = "drawer" };
        }
    }

    private void RunShiftAction(string? action)
    {
        if (ShiftBar is not { } bar)
        {
            return;
        }

        switch (action)
        {
            case "open":
                bar.OpenShiftCommand.Execute(null);
                break;
            case "xreport":
                bar.XReportCommand.Execute(null);
                break;
            case "movement":
                bar.PayInOutCommand.Execute(null);
                break;
            case "handover":
                bar.HandOverCommand.Execute(null);
                break;
            case "close":
                bar.CloseShiftCommand.Execute(null);
                break;
            case "drawer":
                bar.OpenDrawerCommand.Execute(null);
                break;
        }
    }

    // The shift can change under the open tab (opened from the top bar, closed elsewhere): the rows follow it.
    private void OnShiftBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Filter == QueueFilter.Shift && e.PropertyName == nameof(ShiftBarViewModel.Shift))
        {
            RebuildRows();
            Notify();
        }
    }


    private void UpdateExtraCounts()
    {
        Chips[5].Count = _extras?.ActiveOrders.Count;
        Chips[6].Count = _extras?.HeldOrders.Count;
        Chips[7].Count = _extras?.CounterTickets.Count;
    }

    private bool MatchesOrder(OrderSummaryDto order)
    {
        if (ChannelFilter is { } channel && order.OrderType != channel)
        {
            return false;
        }

        var search = SearchText.Trim().TrimStart('#');
        return search.Length == 0
            || order.OrderNumber.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(search, StringComparison.OrdinalIgnoreCase)
            || order.TableCode.Contains(search, StringComparison.OrdinalIgnoreCase)
            || order.WaiterName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (order.CustomerName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private bool MatchesTicket(CounterTicketDto ticket)
    {
        if (ChannelFilter is { } channel && ticket.OrderType != channel)
        {
            return false;
        }

        var search = SearchText.Trim().TrimStart('#');
        return search.Length == 0
            || ticket.OrderNumber.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(search, StringComparison.OrdinalIgnoreCase)
            || ticket.TicketNumber.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (ticket.CustomerName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (ticket.CustomerPhone?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static string ChannelName(OrderType type) => type switch
    {
        OrderType.Takeaway => "Takeaway",
        OrderType.Delivery => "Delivery",
        _ => "Dine-in",
    };

    private static WorkspaceRowViewModel OrderRow(WorkspaceRowKind kind, OrderSummaryDto order, DateTime now)
    {
        var place = order.TableId is null ? ChannelName(order.OrderType) : order.SeatingLabel ?? order.TableCode;
        var who = string.IsNullOrWhiteSpace(order.CustomerName) ? order.WaiterName : $"{order.CustomerName} · {order.WaiterName}";
        var since = order.SubmittedAtUtc ?? order.CreatedAtUtc;
        var items = order.ItemCount == 1 ? "1 item" : $"{order.ItemCount} items";
        return new WorkspaceRowViewModel(
            kind,
            $"{place} · #{order.OrderNumber}",
            $"{who} · {items}",
            $"{Money.Format(order.ApproxTotal)} · {ActiveOrderQueries.Elapsed(since, now)}",
            kind == WorkspaceRowKind.HeldOrder ? "Held" : order.Status.ToString(),
            kind == WorkspaceRowKind.HeldOrder ? "Resume" : order.TableId is null ? "Bill" : "Open",
            canAct: true)
        {
            Order = order,
        };
    }

    private WorkspaceRowViewModel PickupRow(CounterTicketDto ticket, DateTime now)
    {
        var customer = string.IsNullOrWhiteSpace(ticket.CustomerName) ? string.Empty : $"{ticket.CustomerName} · ";
        var ready = ticket.ReadyAtUtc is { } at ? $"ready {ActiveOrderQueries.Elapsed(at, now)}" : "ready";
        return new WorkspaceRowViewModel(
            WorkspaceRowKind.Pickup,
            $"{ticket.TicketNumber} · {ChannelName(ticket.OrderType)} · #{ticket.OrderNumber}",
            ticket.ItemSummary,
            $"{customer}{ready}",
            ticket.IsPaid ? "Paid" : "Payment pending",
            "Hand over",
            canAct: CanHandover)
        {
            Ticket = ticket,
        };
    }

    [RelayCommand]
    private async Task RunRowActionAsync(WorkspaceRowViewModel? row)
    {
        if (row is null || !row.CanAct)
        {
            return;
        }

        switch (row.Kind)
        {
            case WorkspaceRowKind.HeldOrder when row.Order is { } held:
                await _navigation.NavigateToPageAsync<OrderBuilderViewModel>(new OrderBuilderContext(
                    held.TableId,
                    held.TableCode,
                    OrderBuilderMode.EditDraft,
                    held.GuestCount,
                    held.Id,
                    held.OrderNumber,
                    held.OrderType));
                break;
            case WorkspaceRowKind.ActiveOrder when row.Order is { TableId: { } tableId }:
                await _navigation.NavigateToAsync(ModuleRegistry.Tables, tableId);
                break;
            case WorkspaceRowKind.ActiveOrder when row.Order is { } order:
                // Takeaway or delivery: the next step is its bill (requested first when it has not been yet).
                var orders = _services.GetService<IOrdersApi>();
                if (orders is not null)
                {
                    ErrorMessage = await TablelessOrders.OpenAsync(order, _navigation, orders, _billingApi, CanTakePayment);
                }

                break;
            case WorkspaceRowKind.Pickup when row.Ticket is { } ticket:
                await HandOverAsync(ticket);
                break;
            case WorkspaceRowKind.Shift:
                RunShiftAction(row.ShiftAction);
                break;
        }
    }

    // KIT-004 / BD-05: the Phase 8 counter handover command (kitchen.handover). The server decides whether the ticket may leave.
    private async Task HandOverAsync(CounterTicketDto ticket)
    {
        var kitchen = _services.GetService<IKitchenApi>();
        var dialogs = _services.GetService<IDialogService>();
        if (kitchen is null || dialogs is null)
        {
            return;
        }

        var unpaid = ticket.IsPaid ? string.Empty : " Its bill is not paid yet.";
        var who = await dialogs.PromptAsync("Hand over", $"Hand over {ticket.TicketNumber} at the counter.{unpaid} Collected by (optional):", "Hand over");
        if (who is null)
        {
            return;
        }

        var result = await kitchen.HandoverAsync(ticket.TicketId, string.IsNullOrWhiteSpace(who) ? null : who.Trim());
        if (!result.Success)
        {
            _notifications.Error(ApiFailures.Describe(result), result.CorrelationId);
        }
        else
        {
            _notifications.Success($"{ticket.TicketNumber} handed over.");
        }

        await RefreshAsync();
    }

    // ---- BIL-012: combine unpaid bills ----

    private void WireMark(BillQueueItemViewModel item)
    {
        if (item.CanMark && _marked.Contains(item.Id))
        {
            item.IsMarked = true;
        }

        item.PropertyChanged += OnMarkChanged;
    }

    private void OnMarkChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(BillQueueItemViewModel.IsMarked) || sender is not BillQueueItemViewModel item)
        {
            return;
        }

        if (item.IsMarked)
        {
            _marked.Add(item.Id);
        }
        else
        {
            _marked.Remove(item.Id);
        }

        // PX-BILLING (audit 1): the parts of a split bill go together. The server changes every part of a chosen order and refuses a
        // combine that leaves one out, so ticking (or unticking) one part ticks the others: the cashier sees every bill that changes.
        if (!_syncingMarks)
        {
            _syncingMarks = true;
            try
            {
                foreach (var sibling in _pending.Where(b => !ReferenceEquals(b, item) && b.Bill.OrderId == item.Bill.OrderId && b.CanMark))
                {
                    sibling.IsMarked = item.IsMarked;
                }
            }
            finally
            {
                _syncingMarks = false;
            }
        }

        NotifyMarks();
    }

    private bool _syncingMarks;

    private void PruneMarks()
    {
        // Mirror the server (CombineBills): bills of at least two DIFFERENT orders, and every listed bill of a chosen order (the
        // parts of a split) must itself be waiting, unpaid and not held elsewhere, or the whole combine is refused.
        var combinableOrders = _pending.GroupBy(b => b.Bill.OrderId).Where(g => g.All(b => b.CanMark)).Select(g => g.Key).ToHashSet();
        var hasPartner = combinableOrders.Count >= 2;
        _marked.RemoveWhere(id => !_pending.Any(b => b.Id == id && b.CanMark && combinableOrders.Contains(b.Bill.OrderId)));
        foreach (var bill in _pending)
        {
            bill.HasCombinePartner = hasPartner && combinableOrders.Contains(bill.Bill.OrderId);
        }

        NotifyMarks();
    }

    // The server needs two different orders: two parts of one split bill are not a combine.
    private int MarkedOrderCount => _pending.Where(b => _marked.Contains(b.Id)).Select(b => b.Bill.OrderId).Distinct().Count();

    private void NotifyMarks()
    {
        OnPropertyChanged(nameof(MarkedCount));
        OnPropertyChanged(nameof(CanCombine));
        OnPropertyChanged(nameof(CombineText));
        OnPropertyChanged(nameof(ShowCombineBar));
        OnPropertyChanged(nameof(CombineHint));
        OnPropertyChanged(nameof(HasCombineHint));
    }

    /// <summary>
    /// The confirmation text: every bill the server will take back (bill number, part, table or channel, order, total) and their
    /// sum. The server combines exactly the chosen bills (it refuses a split order with a part left out), so this list is the
    /// whole effect of the command.
    /// </summary>
    public string CombinePreview(IReadOnlyList<BillQueueItemViewModel> chosen)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var lines = chosen.Select(b =>
        {
            var part = b.Bill.SplitIndex > 0 || _pending.Count(p => p.Bill.OrderId == b.Bill.OrderId) > 1
                ? $" (part {(char)('A' + b.Bill.SplitIndex)})"
                : string.Empty;
            var place = b.Bill.OrderType == OrderType.DineIn ? b.Bill.SeatingLabel ?? b.Bill.TableCode : $"{ChannelName(b.Bill.OrderType)} {b.Bill.TableCode}".Trim();
            return string.Create(culture, $"•  Bill {b.Bill.BillNumber}{part} · {place} · order #{b.Bill.OrderNumber} · {Money.Format(b.Bill.GrandTotal)}");
        });
        var orders = chosen.Select(b => b.Bill.OrderId).Distinct().Count();
        return $"These {chosen.Count} waiting bills ({orders} orders) are taken back and replaced by ONE new bill:\n\n"
            + string.Join("\n", lines)
            + $"\n\nTotal of these bills: {Money.Format(chosen.Sum(b => b.Bill.GrandTotal))}. Tax and round-off are worked out again on the new bill. No other bill changes.";
    }

    [RelayCommand]
    private async Task CombineAsync()
    {
        var chosen = _pending.Where(b => b.IsMarked && b.CanMark).OrderBy(b => b.Bill.RequestedAtUtc).ToList();
        if (!CanCombine || chosen.Count < 2)
        {
            return;
        }

        var ids = chosen.Select(b => b.Id).ToList();
        var dialogs = _services.GetService<IDialogService>();
        if (dialogs is not null && !await dialogs.ConfirmAsync($"Combine {ids.Count} bills", CombinePreview(chosen), "Combine"))
        {
            return;
        }

        // Nothing stays open (and claimed) while the bills are taken back.
        await SelectAsync(null);
        var result = await _billingApi.CombineAsync(ids);
        if (!result.Success)
        {
            _notifications.Error(ApiFailures.Describe(result), result.CorrelationId);
            await RefreshAsync();
            return;
        }

        _marked.Clear();
        NotifyMarks();
        _notifications.Success("Bills combined.");
        await RefreshAsync();
        if (result.Data is { } combined)
        {
            await SelectAsync(_pending.FirstOrDefault(b => b.Id == combined.Id), combined.Id);
        }
    }
}
