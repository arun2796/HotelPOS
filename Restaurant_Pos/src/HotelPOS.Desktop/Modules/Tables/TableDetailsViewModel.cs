using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Kitchen;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Modules.Orders;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Printing;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Tables;

// One order that can be combined into the open one; the text carries a tick once it is picked.
public sealed record CombineChoiceViewModel(int OrderId, string Text, bool IsPicked);

public sealed record OrderBatchViewModel(string Title, IReadOnlyList<OrderLineViewModel> Lines);

// One physical table of the Add guests panel (UAT 2026-12-10): "Table T01 · 4 chairs" with its chair chips under it.
public sealed record AddGuestTableGroup(int TableId, string Code, IReadOnlyList<ChairPickViewModel> Chairs)
{
    public string Header => $"Table {Code} · {Plural.Count(Chairs.Count, "chair")}";

    public string AutomationId => $"AddGuestsTable_{Code}";
}

// One customer group seated at the table: Bill A · chairs 1,2 · #1010 · waiter. OrderId is null for another waiter's group.
public sealed record GroupChoiceViewModel(string Letter, int? OrderId, string Text)
{
    public bool CanOpen => OrderId is not null;
}

// One chair of the table as the details show it: "C3 · Bill B", its state with icon, and whether the signed-in user may release it (guest left early).
public sealed record ChairChipViewModel(int ChairId, string Label, string StatusText, string? Icon, string? BillLetter, string Caption, int? ActiveOrderId, bool CanRelease, ChairDto Chair)
{
    public bool HasIcon => Icon is not null;
}

public sealed record OrderTicketRowViewModel(
    OrderTicketDto Ticket,
    string Label,
    string StatusText,
    bool IsWaitingForPickup,
    bool IsPicked,
    bool CanConfirmPickup);

public sealed record OrderLineViewModel(int ItemId, string Text, string Detail, string Total, bool IsCancelled, bool CanCancel,
    int Quantity = 1, KitchenOrderStatus? TicketStatus = null, string? NoteText = null)
{
    public bool HasDetail => Detail.Length > 0;

    // ORD-007: a line the kitchen has had can be reduced (more than one portion) or re-noted (not once the dish is ready).
    public bool CanReduce => CanCancel && Quantity > 1;

    public bool CanEditNote => CanCancel && TicketStatus != KitchenOrderStatus.Ready;

    public bool StartedInKitchen => TicketStatus is KitchenOrderStatus.Preparing or KitchenOrderStatus.Ready;
}

public sealed partial class TableDetailsViewModel : ViewModelBase
{
    public const string ChangedByAnotherTerminal = "Table was changed by another terminal. The latest status is shown.";

    private const int MaxGuestDigits = 2;

    private readonly IFloorApi _floorApi;
    private readonly IOrdersApi _ordersApi;

    // Phase 12 (SEC-008): the server's list of what this user may do with the shown order; null until loaded or when the server has no such endpoint.
    private HotelPOS.Contracts.Security.CapabilitiesDto? _caps;

    private bool Allowed(string action, bool localRule) => _caps is null ? localRule : _caps.Has(action);

    private readonly ILocalDraftStore _drafts;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;
    private readonly Action<TableDto> _applyTable;
    private readonly Func<Task> _refreshMap;
    private readonly bool _canTakeOrders;
    private readonly bool _canConfirmPickup;
    private readonly bool _isManager;
    private readonly bool _isCashier;
    private readonly int? _currentUserId;
    private readonly IReservationsApi? _reservationsApi;
    private readonly Func<IEnumerable<TableTileViewModel>>? _mergeCandidates;
    private readonly IDocumentPrinter? _printer;
    private Guid? _billRequestKey;

    public TableDetailsViewModel(
        IFloorApi floorApi,
        IOrdersApi ordersApi,
        ILocalDraftStore drafts,
        INavigationService navigation,
        IDialogService dialogs,
        INotificationService notifications,
        Action<TableDto> applyTable,
        Func<Task> refreshMap,
        bool canTakeOrders,
        bool isManager = false,
        bool isCashier = false,
        IReservationsApi? reservationsApi = null,
        Func<IEnumerable<TableTileViewModel>>? mergeCandidates = null,
        IDocumentPrinter? printer = null,
        bool? canConfirmPickup = null,
        int? currentUserId = null)
    {
        _currentUserId = currentUserId;
        // Only a waiter or a manager may confirm pickup on the server (KIT-009); callers that do not say fall back to "can take orders".
        _canConfirmPickup = canConfirmPickup ?? canTakeOrders;
        _mergeCandidates = mergeCandidates;
        _printer = printer;
        _floorApi = floorApi;
        _ordersApi = ordersApi;
        _drafts = drafts;
        _navigation = navigation;
        _dialogs = dialogs;
        _notifications = notifications;
        _applyTable = applyTable;
        _refreshMap = refreshMap;
        _canTakeOrders = canTakeOrders;
        _isManager = isManager;
        _isCashier = isCashier;
        _reservationsApi = reservationsApi;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(OccupiedSinceText), nameof(ShowKeypad), nameof(HasSeveralGroups), nameof(GroupChoices), nameof(HasGroupChoices), nameof(FreeChairCount))]
    private TableTileViewModel? _table;

    [ObservableProperty]
    private string _guestInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOrder), nameof(OrderTitle), nameof(OrderStatusText), nameof(OrderTotalText), nameof(ShowKeypad),
        nameof(HasBill), nameof(BillStatusText))]
    private OrderDetailDto? _order;

    [ObservableProperty]
    private IReadOnlyList<OrderBatchViewModel> _batches = Array.Empty<OrderBatchViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTickets))]
    private IReadOnlyList<OrderTicketRowViewModel> _tickets = Array.Empty<OrderTicketRowViewModel>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasBillDetail),
        nameof(BillHeaderText),
        nameof(BillPaymentStateText),
        nameof(BillFoodSubtotalText),
        nameof(BillParcelChargesText),
        nameof(HasBillParcelCharges),
        nameof(BillDiscountText),
        nameof(HasBillDiscount),
        nameof(BillTaxableText),
        nameof(BillTaxRows),
        nameof(BillRoundOffText),
        nameof(HasBillRoundOff),
        nameof(CanPreviewOrPrintBill),
        nameof(BillGrandTotalText),
        nameof(BillPaidText),
        nameof(BillOutstandingText))]
    private BillDetailDto? _billDetail;

    public bool HasTickets => Tickets.Count > 0;
    public bool HasBillDetail => BillDetail is not null;
    public string BillHeaderText => BillDetail is null ? string.Empty : (BillDetail.InvoiceNumber ?? $"Pre-payment Bill #{BillDetail.BillNumber}");
    public string BillPaymentStateText => BillDetail switch
    {
        null => string.Empty,
        { Status: BillStatus.Settled } => "Paid",
        { PaidAmount: > 0 } => "Partially paid",
        _ => "Payment pending",
    };
    public string BillFoodSubtotalText => BillDetail is null ? string.Empty : Money.Format(BillDetail.FoodSubtotal);
    public string BillParcelChargesText => BillDetail is null ? string.Empty : Money.Format(BillDetail.ParcelCharges);
    public bool HasBillParcelCharges => BillDetail is { ParcelCharges: > 0 };
    public string BillDiscountText => BillDetail is null ? string.Empty : "-" + Money.Format(BillDetail.DiscountAmount);
    public bool HasBillDiscount => BillDetail is { DiscountAmount: > 0 };
    public string BillTaxableText => BillDetail is null ? string.Empty : Money.Format(BillDetail.TaxableAmount);
    public IReadOnlyList<string> BillTaxRows => BillDetail?.TaxBreakup.Select(t => $"{t.Label}: {Money.Format(t.TaxAmount)}").ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();
    public string BillRoundOffText => BillDetail is null ? string.Empty : Money.Format(BillDetail.RoundOff);
    public bool HasBillRoundOff => BillDetail is { RoundOff: not 0 };
    public string BillGrandTotalText => BillDetail is null ? string.Empty : Money.Format(BillDetail.GrandTotal);
    public string BillPaidText => BillDetail is null ? string.Empty : Money.Format(BillDetail.PaidAmount);
    public string BillOutstandingText => BillDetail is null ? string.Empty : Money.Format(BillDetail.BalanceDue);

    // "Seat A+B · Preparing": each seat group's own kitchen status, so one group's progress is never shown as another's.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeatGroups))]
    private IReadOnlyList<string> _seatGroupLines = Array.Empty<string>();

    public bool HasSeatGroups => SeatGroupLines.Count > 0;

    private static string SeatGroupText(HotelPOS.Contracts.Orders.SeatGroupStatusDto group) =>
        $"Seat {group.SeatCode}  ·  " + group.KitchenStatus switch
        {
            null => "not sent",
            HotelPOS.Contracts.Enums.KitchenOrderStatus.New => "waiting for the kitchen",
            HotelPOS.Contracts.Enums.KitchenOrderStatus.Accepted => "accepted",
            HotelPOS.Contracts.Enums.KitchenOrderStatus.Preparing => "preparing",
            HotelPOS.Contracts.Enums.KitchenOrderStatus.Ready => "waiting for pickup",
            HotelPOS.Contracts.Enums.KitchenOrderStatus.Completed => "picked",
            _ => "served",
        };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewOrderText))]
    private bool _hasLocalDraft;

    public bool IsOpen => Table is not null;

    public bool HasOrder => Order is not null;

    // Guests are keyed for a free table (Occupy, New order) and for a new group on the free chairs of a shared table (UAT-01).
    public bool ShowKeypad => (Table?.IsAvailable == true && !HasSeatedGroups) || (_canTakeOrders && IsSharingTable);

    public string OccupiedSinceText => Table?.OccupiedAtUtc is { } since ? since.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) : "—";

    public string OrderTitle => Order is null ? "No order" : $"Order #{Order.OrderNumber} · {Order.WaiterName}";

    public string OrderStatusText => Order is null ? string.Empty : StatusLabels.For(Order.Status);

    public string OrderTotalText => Order is null ? string.Empty : $"Total {Order.ApproxSubtotal.ToString("N2", CultureInfo.CurrentCulture)}";

    public bool HasBill => Order?.Bill is not null;

    public string BillStatusText => Order?.Bill switch
    {
        null => string.Empty,
        { Status: BillStatus.Settled } bill => $"Paid · {Money.Format(bill.GrandTotal)}",
        { PaidAmount: > 0 } bill => $"Bill at counter · {Money.Format(bill.PaidAmount)} of {Money.Format(bill.GrandTotal)} paid",
        var bill => $"Bill at counter · {Money.Format(bill.GrandTotal)}",
    };

    public IReadOnlyList<string> Keys { get; } = new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9" };

    // FLR-001: with several customer groups at the table nothing is "the table's order". The groups are listed and the
    // order of the chosen group opens; until one is chosen there is no order, so no Request bill / Cancel to misapply.
    private int? _selectedGroupOrderId;

    [ObservableProperty]
    private string? _selectedGroupLetter;

    public bool HasSeveralGroups => Table?.HasSeveralGroups == true;

    // UAT-04: a group that has paid but still sits (BD-01) is no longer an "active" bill letter and is never the table's current order; only its
    // PaidSeated chairs still name its order. Those groups are listed with the active ones so the operator can open them and mark them departed.
    private sealed record PaidGroup(int OrderId, int? OrderNumber, string? Letter, string? WaiterName, IReadOnlyList<int> ChairNumbers);

    private static IReadOnlyList<PaidGroup> PaidGroupsOf(TableTileViewModel table) => table.Chairs
        .Where(c => c.Status == ChairStatus.PaidSeated && c.ActiveOrderId is not null)
        .GroupBy(c => c.ActiveOrderId!.Value)
        .Select(g => new PaidGroup(g.Key, g.First().ActiveOrderNumber, g.First().BillLetter, g.First().WaiterName, g.Select(c => c.Number).OrderBy(n => n).ToList()))
        .OrderBy(g => g.Letter, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public bool HasGroupChoices => GroupChoices.Count > 0;

    public IReadOnlyList<GroupChoiceViewModel> GroupChoices
    {
        get
        {
            if (Table is not { } table)
            {
                return Array.Empty<GroupChoiceViewModel>();
            }

            var paid = PaidGroupsOf(table);
            if (!table.HasSeveralGroups && paid.Count == 0)
            {
                return Array.Empty<GroupChoiceViewModel>();
            }

            var choices = table.ActiveGroups.Select(g => new GroupChoiceViewModel(
                g.Letter,
                g.OrderId,
                $"Bill {g.Letter} · {ChairsText(g.ChairNumbers)}"
                    + (g.OrderNumber is { } number ? $" · #{number}" : " · occupied")
                    + (string.IsNullOrWhiteSpace(g.WaiterName) ? string.Empty : $" · {g.WaiterName}"))).ToList();
            foreach (var group in paid.Where(p => choices.All(c => c.OrderId != p.OrderId)))
            {
                choices.Add(new GroupChoiceViewModel(
                    group.Letter ?? string.Empty,
                    group.OrderId,
                    (string.IsNullOrWhiteSpace(group.Letter) ? "Paid group" : $"Bill {group.Letter}") + $" · {ChairsText(group.ChairNumbers)}"
                        + (group.OrderNumber is { } number ? $" · #{number}" : string.Empty)
                        + " · paid, still seated"
                        + (string.IsNullOrWhiteSpace(group.WaiterName) ? string.Empty : $" · {group.WaiterName}")));
            }

            return choices;
        }
    }

    // The order the details show: the group the operator picked, else the table's only active group, else the only paid group still seated.
    private int? TargetOrderId => Table is not { } table
        ? null
        : _selectedGroupOrderId ?? (table.HasSeveralGroups ? null : table.CurrentOrderId ?? SolePaidGroupOrderId(table));

    private static int? SolePaidGroupOrderId(TableTileViewModel table) =>
        table.ActiveGroups.Count == 0 && PaidGroupsOf(table) is { Count: 1 } paid ? paid[0].OrderId : null;

    // UAT-01: chairs nobody holds; a new customer group can sit on them while other groups stay (Android does the same).
    public int FreeChairCount => Table?.Chairs.Count(c => c.Status == ChairStatus.Free) ?? 0;

    // Some chair is held by a group (ordering, at the bill, or paid and still seated), or names an order.
    private bool HasSeatedGroups => Table is { } table
        && table.Chairs.Any(c => c.ActiveOrderId is not null || c.Status is ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated);

    // Another group sits here and chairs are left: a new order takes free chairs. Never on joined tables, whose party owns every chair (MT2);
    // the server refuses the same.
    private bool IsSharingTable => HasSeatedGroups && FreeChairCount > 0
        && Table is { IsMerged: false, HasCompanions: false, TableGroupId: null } table && table.Status is not (TableStatus.OutOfService or TableStatus.Cleaning);

    private static string ChairsText(IReadOnlyList<int> chairs) => chairs.Count == 0 ? "no chairs" : $"chair{(chairs.Count > 1 ? "s" : string.Empty)} {string.Join(",", chairs)}";

    [RelayCommand]
    private async Task SelectGroupAsync(GroupChoiceViewModel? choice)
    {
        if (choice?.OrderId is not { } orderId)
        {
            return;
        }

        _selectedGroupOrderId = orderId;
        SelectedGroupLetter = choice.Letter;
        await ReloadOrderAsync();
    }

    public bool ShowOccupy => Table?.IsAvailable == true && !HasSeatedGroups;

    public bool ShowSeatReservation => Table is { HasUpcomingReservation: true, IsAvailable: true } && !HasSeatedGroups;

    // UAT-04: a table whose chairs are still held (a paid group sitting) is never "released": that left the chairs PaidSeated on a free table.
    // The group is marked departed instead, which frees only its chairs. The server refuses the same.
    public bool ShowRelease => Table is { IsOccupied: true, CurrentOrderId: null, IsMerged: false } && !HasSeatedGroups;

    public bool ShowNewOrder => _canTakeOrders && Table is { IsMerged: false } table && table.Status != TableStatus.OutOfService
        && (IsSharingTable || (!HasSeatedGroups && table.CurrentOrderId is null && (table.IsAvailable || table.IsOccupied)));

    // Merge: a party too big for one table pushes a second, free table against it. Only while the party is seated
    // and the bill has not been asked for.
    public bool ShowMerge => _canTakeOrders && Table is { IsMerged: false } table
        && table.Status is TableStatus.Occupied or TableStatus.Ordering or TableStatus.Preparing or TableStatus.Ready;

    public bool ShowUnmerge => _canTakeOrders && Table is { IsMerged: true };

    [ObservableProperty]
    private bool _isMergePickerOpen;

    [ObservableProperty]
    private IReadOnlyList<TableTileViewModel> _mergeChoices = Array.Empty<TableTileViewModel>();

    public bool HasMergeChoices => MergeChoices.Count > 0;

    // ---- Combine orders (Phase 5, MT7): pick other active orders, read what would happen, confirm with a reason ----

    public bool ShowCombine => Allowed(OrderActions.Combine, _canTakeOrders && Order is { CanModify: true } order
        && order.Status is OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing or OrderStatus.Ready or OrderStatus.Served);

    [ObservableProperty]
    private bool _isCombineOpen;

    [ObservableProperty]
    private IReadOnlyList<CombineChoiceViewModel> _combineChoices = Array.Empty<CombineChoiceViewModel>();

    [ObservableProperty]
    private string _combinePreviewText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _combineWarnings = Array.Empty<string>();

    [ObservableProperty]
    private string? _combineBlockedReason;

    [ObservableProperty]
    private string _combineReason = "Customers joined the party";

    private ConsolidationPreviewDto? _combinePreview;
    private readonly HashSet<int> _combinePicked = new();
    private List<OrderSummaryDto> _combineCandidates = new();

    public bool HasCombineWarnings => CombineWarnings.Count > 0;

    public bool HasCombineBlockedReason => !string.IsNullOrEmpty(CombineBlockedReason);

    public bool CanConfirmCombine => !IsBusy && _combinePreview is { CanConsolidate: true } && !string.IsNullOrWhiteSpace(CombineReason);

    partial void OnCombineReasonChanged(string value) => RefreshCombine();

    partial void OnCombineWarningsChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(HasCombineWarnings));

    partial void OnCombineBlockedReasonChanged(string? value) => OnPropertyChanged(nameof(HasCombineBlockedReason));

    private void RefreshCombine()
    {
        OnPropertyChanged(nameof(CanConfirmCombine));
        ConfirmCombineCommand.NotifyCanExecuteChanged();
    }

    private void ResetCombinePreview()
    {
        _combinePreview = null;
        CombinePreviewText = string.Empty;
        CombineWarnings = Array.Empty<string>();
        CombineBlockedReason = null;
        RefreshCombine();
    }

    private void RebuildCombineChoices() =>
        CombineChoices = _combineCandidates
            .Select(o => new CombineChoiceViewModel(o.Id, $"{(_combinePicked.Contains(o.Id) ? "✓ " : string.Empty)}#{o.OrderNumber} · {o.TableCode}{(string.IsNullOrWhiteSpace(o.BillLetter) ? string.Empty : $" · Bill {o.BillLetter}")} · {Plural.Count(o.GuestCount, "guest")}", _combinePicked.Contains(o.Id)))
            .ToList();

    [RelayCommand]
    private async Task CombineAsync()
    {
        var order = Order;
        if (order is null)
        {
            return;
        }

        _combinePicked.Clear();
        ResetCombinePreview();
        await ExecuteAsync(async () =>
        {
            var active = await _ordersApi.GetActiveAsync();
            if (!active.Success || active.Data is null)
            {
                ErrorMessage = ApiFailures.Describe(active);
                return;
            }

            // Orders still being worked on (no drafts, nothing at the bill): the same ones the server accepts.
            _combineCandidates = active.Data
                .Where(o => o.Id != order.Id && o.Status is not (OrderStatus.Draft or OrderStatus.BillRequested or OrderStatus.Billed or OrderStatus.Paid or OrderStatus.Completed or OrderStatus.Cancelled))
                .OrderBy(o => o.OrderNumber)
                .ToList();
            RebuildCombineChoices();
            IsCombineOpen = true;
        });
    }

    [RelayCommand]
    private async Task TogglePickAsync(CombineChoiceViewModel? choice)
    {
        var order = Order;
        if (choice is null || order is null)
        {
            return;
        }

        if (!_combinePicked.Add(choice.OrderId))
        {
            _combinePicked.Remove(choice.OrderId);
        }

        RebuildCombineChoices();
        ResetCombinePreview();
        if (_combinePicked.Count == 0)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.GetConsolidationPreviewAsync(order.Id, _combinePicked.OrderBy(i => i).ToList());
            if (!result.Success || result.Data is not { } preview)
            {
                ErrorMessage = ApiFailures.Describe(result);
                return;
            }

            _combinePreview = preview;
            CombineBlockedReason = preview.CanConsolidate ? null : preview.BlockedReason;
            CombineWarnings = preview.Warnings;
            CombinePreviewText = preview.CanConsolidate
                ? $"{Plural.Count(preview.LinesMoved, "line")} ({Plural.Count(preview.QuantityMoved, "dish")}) move into #{preview.TargetOrderNumber} · {Plural.Count(preview.Tickets.Count, "kitchen ticket")} keep their numbers · {Plural.Count(preview.GuestsAfter, "guest")} after · from {string.Join(", ", preview.Sources.Select(s => $"#{s.OrderNumber} ({s.TableCode})"))}"
                : string.Empty;
        });
        RefreshCombine();
    }

    [RelayCommand(CanExecute = nameof(CanConfirmCombine))]
    private async Task ConfirmCombineAsync()
    {
        var order = Order;
        if (order is null || _combinePreview is not { CanConsolidate: true } preview || !CanConfirmCombine)
        {
            return;
        }

        var request = new ConsolidateOrdersRequest
        {
            TargetOrderId = order.Id,
            SourceOrderIds = _combinePicked.OrderBy(i => i).ToList(),
            RowVersions = preview.RowVersions,
            Reason = CombineReason.Trim(),
        };
        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.ConsolidateAsync(request, Guid.NewGuid());
            if (result.Success)
            {
                _notifications.Success($"Orders combined into #{order.OrderNumber}.");
                IsCombineOpen = false;
                ResetCombinePreview();
                await _refreshMap();
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    [RelayCommand]
    private void CancelCombine()
    {
        IsCombineOpen = false;
        _combinePicked.Clear();
        ResetCombinePreview();
    }

    public bool ShowOpenOrder => Order is { Status: OrderStatus.Draft, CanModify: true };

    public bool ShowAddItems => Allowed(OrderActions.AddItems, Order is { CanModify: true } order
        && order.Status is OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing or OrderStatus.Ready or OrderStatus.Served);

    // AO3 (Phase 6): a bill request is taken back by the order's waiter, a manager or the counter; the server checks the same and a claimed bill.
    public bool ShowWithdrawBill => _canTakeOrders && Order is { Status: OrderStatus.BillRequested } order
        && (_isManager || _isCashier || _currentUserId is null || order.WaiterId == _currentUserId);

    // A paid order is never changed: new items become a supplemental order ("Bill A+"); the builder sends them that way.
    // Only while the party is still here (chairs held, or the table not free yet); a takeaway has no table. The server checks the same.
    public bool ShowAddSupplemental => _canTakeOrders && Order is { Status: OrderStatus.Paid or OrderStatus.Completed } order
        && (order.TableId is null || order.Chairs.Any(c => c.IsActive) || Table is { Status: not TableStatus.Available });

    public bool ShowServe => Allowed(OrderActions.Serve, _canConfirmPickup && _canTakeOrders && Order is { } order && order.Tickets.Any(t => t.Status == KitchenOrderStatus.Ready));

    public bool ShowCancelOrder => Allowed(OrderActions.Cancel, Order is { CanModify: true } order
        && order.Status is OrderStatus.Draft or OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing or OrderStatus.Ready);

    public bool ShowRequestBill => Allowed(OrderActions.RequestBill, Order is { Bill: null, Status: OrderStatus.Served or OrderStatus.Ready } order
        && (order.CanModify || _isCashier || _isManager));

    // The group has paid and still sits (PaidSeated): its own waiter or a manager marks it gone, which frees only its chairs. The server checks the same.
    // UAT-04: the server's capability decides (the cashier who took the payment may release the group too); the local rule is the fallback.
    public bool ShowMarkDeparted => Order is { Status: OrderStatus.Paid or OrderStatus.Completed } order && order.Chairs.Any(c => c.IsActive)
        && Allowed(OrderActions.MarkDeparted, _canTakeOrders && (_isManager || _currentUserId is null || order.WaiterId == _currentUserId));

    // One guest of a group of several leaves early; a group keeps at least one chair (cancel, or mark it departed once paid).
    public bool ShowReleaseChair => Allowed(OrderActions.ReleaseChair, _canTakeOrders && Order is { CanModify: true } order && order.Chairs.Count(c => c.IsActive) > 1);

    // Chairs wiped after a group left (Floor.CleaningRequired) go back to Free.
    public bool ShowCleanChairs => _canTakeOrders && Table is { } table && table.Chairs.Any(c => c.Status == ChairStatus.Cleaning);

    // The chairs with their state, icon and bill letter (TC3, UX9).
    public IReadOnlyList<ChairChipViewModel> ChairChips
    {
        get
        {
            if (Table is not { } table)
            {
                return Array.Empty<ChairChipViewModel>();
            }

            var own = ShowReleaseChair ? Order!.Chairs.Where(c => c.IsActive).Select(c => c.ChairId).ToHashSet() : new HashSet<int>();
            // The party of joined tables sits on all of them: every table's chairs, named by table once there are two (MT3, MT4).
            var companions = table.HasCompanions
                ? (_mergeCandidates?.Invoke() ?? Array.Empty<TableTileViewModel>()).Where(t => t.MergedIntoTableId == table.Id).OrderBy(t => t.Code, StringComparer.OrdinalIgnoreCase).ToList()
                : new List<TableTileViewModel>();
            var qualify = companions.Count > 0;
            var chairs = table.Chairs.OrderBy(c => c.Number).Concat(companions.SelectMany(t => t.Chairs.OrderBy(c => c.Number)));
            return chairs.Select(c =>
            {
                var label = qualify ? c.Label : $"C{c.Number}";
                var caption = string.IsNullOrWhiteSpace(c.BillLetter) ? label : $"{label} · Bill {c.BillLetter}";
                return new ChairChipViewModel(c.Id, label, ChairDto.StatusLabel(c.Status), ChairDto.StatusIcon(c.Status), c.BillLetter, caption, c.ActiveOrderId, own.Contains(c.Id), c);
            }).ToList();
        }
    }

    // Client UAT 2026-12-09 (merged tables): with Bill A seated and chairs free, "New order" read like "more for this table" and created Bill B. The two
    // ways on are named apart now: Add guests (same order, same bill) and New customer · Bill B (an independent order on the free chairs).
    public string NewOrderText => HasLocalDraft ? "Resume order"
        : IsSharingTable ? $"New customer{(NextBillLetter is { } next ? $" · Bill {next}" : string.Empty)} · {Plural.Count(FreeChairCount, "free chair")}"
        : "New order";

    private string? NextBillLetter => Table?.BillLetters.FirstOrDefault(b => b.State == BillLetterState.Free)?.Letter;

    // ---- Client UAT 2026-12-09 (merged tables): Add guests to the open bill (same order, more chairs, on this table or any table joined to it) ----

    // The tables of the party: the primary (this table, or the one it is joined to) and every table joined to it, each with its own chairs.
    private IReadOnlyList<TableTileViewModel> MemberTables
    {
        get
        {
            if (Table is not { } table)
            {
                return Array.Empty<TableTileViewModel>();
            }

            var all = (_mergeCandidates?.Invoke() ?? Array.Empty<TableTileViewModel>()).ToList();
            var primaryId = table.MergedIntoTableId ?? table.Id;
            var primary = table.Id == primaryId ? table : all.FirstOrDefault(t => t.Id == primaryId) ?? table;
            return all.Where(t => t.MergedIntoTableId == primaryId && t.Id != table.Id)
                .Concat(table.Id == primaryId ? Array.Empty<TableTileViewModel>() : new[] { table })
                .Where(t => t.Id != primary.Id)
                .OrderBy(t => t.Code, StringComparer.OrdinalIgnoreCase)
                .Prepend(primary)
                .ToList();
        }
    }

    // "T01 + T02 · Bill A · #1012 · 8 of 10 chairs allocated · 2 free": the party's tables, bill, order and chairs at a glance.
    public string GroupSummaryText
    {
        get
        {
            var members = MemberTables;
            if (members.Count == 0 || (members.Count == 1 && Order is null))
            {
                return string.Empty;
            }

            var chairs = members.SelectMany(t => t.Chairs).ToList();
            var held = chairs.Count(c => c.Status is ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated);
            var free = chairs.Count(c => c.Status == ChairStatus.Free);
            var parts = new List<string> { string.Join(" + ", members.Select(t => t.Code)) };
            if (Order is { } order)
            {
                if (!string.IsNullOrWhiteSpace(order.BillLetter))
                {
                    parts.Add($"Bill {order.BillLetter}");
                }

                parts.Add($"#{order.OrderNumber}");
                parts.Add(Plural.Count(order.GuestCount, "guest"));
            }

            parts.Add($"{held} of {chairs.Count} chairs allocated");
            parts.Add($"{free} free");
            return string.Join(" · ", parts);
        }
    }

    public bool HasGroupSummary => GroupSummaryText.Length > 0;

    private IReadOnlyList<ChairDto> FreeChairsOfParty => MemberTables.SelectMany(t => t.Chairs).Where(c => c.Status == ChairStatus.Free).ToList();

    // The open bill may take more guests while dishes can still be added to it (not at the bill), by the same people who may change its chairs.
    public bool ShowAddGuests => _canTakeOrders && Order is { CanModify: true, TableId: not null } order
        && order.Status is OrderStatus.Draft or OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.Preparing or OrderStatus.Ready or OrderStatus.Served
        && (_caps is null || _caps.Has(OrderActions.AddItems) || _caps.Has(OrderActions.ReleaseChair))
        && FreeChairsOfParty.Count > 0;

    public string AddGuestsText => Order is { BillLetter: { Length: > 0 } letter } ? $"Add guests to Bill {letter}" : "Add guests";

    [ObservableProperty]
    private bool _isAddGuestsOpen;

    // Every chair of the party's tables: this bill's chairs ticked and fixed, free chairs to tick, the rest greyed with their state.
    public ObservableCollection<ChairPickViewModel> AddGuestChairs { get; } = new();

    public string AddGuestsTitle => Order is { } order
        ? $"{AddGuestsText} · order #{order.OrderNumber}"
        : "Add guests";

    public string AddGuestsSummary
    {
        get
        {
            var now = Order?.GuestCount ?? 0;
            var adding = AddGuestChairs.Count(c => c.IsSelected && !c.IsOwn);
            return adding == 0
                ? $"{Plural.Count(now, "guest")} now. Tick the free chairs the new guests sit on."
                : $"{Plural.Count(now, "guest")} + {adding} = {Plural.Count(now + adding, "guest")} on one bill. Their food goes on the same order as a new KOT.";
        }
    }


    // ---- Add guests panel readouts (UAT 2026-12-10): all computed from the chairs already listed, no extra calls ----

    // The chairs grouped by physical table ("Table T01 · 4 chairs"), in the order of the party's tables.
    public IReadOnlyList<AddGuestTableGroup> AddGuestTables { get; private set; } = Array.Empty<AddGuestTableGroup>();

    // "Order #1012 · T01 + T02": which bill and which tables the new guests join.
    public string AddGuestsIdentityText => Order is { } order
        ? $"Order #{order.OrderNumber} · {string.Join(" + ", MemberTables.Select(t => t.Code))}"
        : string.Empty;

    // Guests on the bill now.
    public int AddGuestsExisting => Order?.GuestCount ?? 0;

    // Chairs of every table of the party (the bill's own, taken, and free ones).
    public int AddGuestsCapacity => AddGuestChairs.Count;

    // Free chairs ticked in this panel and not yet confirmed.
    public int AddGuestsNewlySelected => AddGuestChairs.Count(c => c.IsSelected && !c.IsOwn);

    // Guests on the bill if Confirm is pressed now.
    public int AddGuestsUpdatedTotal => AddGuestsExisting + AddGuestsNewlySelected;

    // Free chairs still left after this selection.
    public int AddGuestsRemainingFree => Math.Max(0, AddGuestChairs.Count(c => c.IsFree) - AddGuestsNewlySelected);

    // The Confirm button names what it will do: "Confirm guests" until a chair is ticked, then "Confirm 2 guests".
    public string ConfirmAddGuestsText => AddGuestsNewlySelected == 0 ? "Confirm guests" : $"Confirm {Plural.Count(AddGuestsNewlySelected, "guest")}";

    private void RaiseAddGuestsReadouts()
    {
        foreach (var name in new[] { nameof(AddGuestsSummary), nameof(AddGuestsIdentityText), nameof(AddGuestsExisting), nameof(AddGuestsCapacity), nameof(AddGuestsNewlySelected), nameof(AddGuestsUpdatedTotal), nameof(AddGuestsRemainingFree), nameof(ConfirmAddGuestsText) })
        {
            OnPropertyChanged(name);
        }
    }

    private bool CanConfirmAddGuests() => !IsBusy && IsAddGuestsOpen && AddGuestChairs.Any(c => c.IsSelected && !c.IsOwn);

    private bool CanOpenAddGuests() => !IsBusy && ShowAddGuests;

    [RelayCommand(CanExecute = nameof(CanOpenAddGuests))]
    private void OpenAddGuests()
    {
        ErrorMessage = null;
        RebuildAddGuestChairs();
    }

    // The chairs as they are now (after a refusal too, keeping the message that says which chair was taken).
    private void RebuildAddGuestChairs()
    {
        if (Order is not { } order)
        {
            return;
        }

        foreach (var old in AddGuestChairs)
        {
            old.PropertyChanged -= OnAddGuestChairChanged;
        }

        AddGuestChairs.Clear();
        var groups = new List<AddGuestTableGroup>();
        var own = order.Chairs.Where(c => c.IsActive).Select(c => c.ChairId).ToHashSet();
        var members = MemberTables;
        foreach (var member in members)
        {
            var tablePicks = new List<ChairPickViewModel>();
            foreach (var chair in member.Chairs.OrderBy(c => c.Number))
            {
                var dto = own.Contains(chair.Id) ? chair with { ActiveOrderId = order.Id } : chair;
                var pick = new ChairPickViewModel(dto, member.Code, order.Id, qualify: members.Count > 1) { IsSelected = own.Contains(chair.Id) };
                pick.PropertyChanged += OnAddGuestChairChanged;
                AddGuestChairs.Add(pick);
                tablePicks.Add(pick);
            }

            groups.Add(new AddGuestTableGroup(member.Id, member.Code, tablePicks));
        }

        AddGuestTables = groups;
        OnPropertyChanged(nameof(AddGuestTables));
        IsAddGuestsOpen = true;
        OnPropertyChanged(nameof(AddGuestsTitle));
        RaiseAddGuestsReadouts();
        ConfirmAddGuestsCommand.NotifyCanExecuteChanged();
    }

    private void OnAddGuestChairChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChairPickViewModel.IsSelected))
        {
            RaiseAddGuestsReadouts();
            ConfirmAddGuestsCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void CancelAddGuests() => IsAddGuestsOpen = false;

    // One server step: the chairs and the guest count of this same order (never a new order or bill). A chair somebody took meanwhile is
    // refused by name and nothing changes; the panel reloads what is really free.
    [RelayCommand(CanExecute = nameof(CanConfirmAddGuests))]
    private async Task ConfirmAddGuestsAsync()
    {
        if (Order is not { } order)
        {
            return;
        }

        var add = AddGuestChairs.Where(c => c.IsSelected && !c.IsOwn && c.IsFree).ToList();
        if (add.Count == 0)
        {
            return;
        }

        var guests = order.GuestCount + add.Count;
        var bill = string.IsNullOrWhiteSpace(order.BillLetter) ? $"order #{order.OrderNumber}" : $"Bill {order.BillLetter} (#{order.OrderNumber})";
        var ok = false;
        string? refusal = null;
        await ExecuteAsync(async () =>
        {
            var request = new ChangeOrderChairsRequest
            {
                AddChairIds = add.Select(c => c.Id).ToList(),
                Reason = ChairReleaseReason.Moved,
                GuestCount = guests,
                RowVersion = order.RowVersion,
            };
            var result = await _ordersApi.ChangeChairsAsync(order.Id, request);
            if (result.Success && result.Data is { } changed)
            {
                ok = true;
                _notifications.Success($"{Plural.Count(add.Count, "guest")} added to {bill} on {string.Join(", ", add.Select(c => c.Label))} · {Plural.Count(changed.GuestCount, "guest")} now.");
                await _refreshMap();
            }
            else
            {
                refusal = ApiFailures.Describe(result);
                await _refreshMap();
            }
        });

        await ReloadOrderAsync();
        if (ok)
        {
            IsAddGuestsOpen = false;
        }
        else
        {
            // Nothing changed on the server: say why (which chair was taken, the bill was asked for) and show what is free now.
            ErrorMessage = refusal ?? ErrorMessage;
            RebuildAddGuestChairs();
        }
    }

    public void Show(TableTileViewModel? table)
    {
        _selectedGroupOrderId = null;
        SelectedGroupLetter = null;
        IsAddGuestsOpen = false;
        Table = table;
        GuestInput = string.Empty;
        ErrorMessage = null;
        Order = null;
        BillDetail = null;
        Batches = Array.Empty<OrderBatchViewModel>();
        Tickets = Array.Empty<OrderTicketRowViewModel>();
        _ = ReloadOrderAsync();
    }

    public void OnTableChanged()
    {
        OnPropertyChanged(nameof(OccupiedSinceText));
        OnPropertyChanged(nameof(ShowKeypad));
        OnPropertyChanged(nameof(HasSeveralGroups));
        OnPropertyChanged(nameof(GroupChoices));
        OnPropertyChanged(nameof(HasGroupChoices));
        OnPropertyChanged(nameof(ChairChips));
        OnPropertyChanged(nameof(ShowCleanChairs));
        OnPropertyChanged(nameof(FreeChairCount));
        MarkChairsCleanCommand.NotifyCanExecuteChanged();
        // A chosen group that has left the table (departed, moved, cancelled) is dropped; one still holding chairs here stays chosen.
        if (_selectedGroupOrderId is { } chosen
            && (Table is not { } current || (current.ActiveGroups.All(g => g.OrderId != chosen) && current.Chairs.All(c => c.ActiveOrderId != chosen))))
        {
            _selectedGroupOrderId = null;
            SelectedGroupLetter = null;
        }

        if (TargetOrderId != Order?.Id)
        {
            _ = ReloadOrderAsync();
        }

        RefreshCommands();
    }

    public async Task ReloadOrderAsync()
    {
        var table = Table;
        HasLocalDraft = table is not null && _drafts.HasDraftForTable(_currentUserId ?? 0, table.Id);
        if (table is null || TargetOrderId is not { } orderId)
        {
            _caps = null;
            Order = null;
            BillDetail = null;
            Batches = Array.Empty<OrderBatchViewModel>();
            Tickets = Array.Empty<OrderTicketRowViewModel>();
            SeatGroupLines = Array.Empty<string>();
            RefreshCommands();
            return;
        }

        var result = await _ordersApi.GetAsync(orderId);
        if (!ReferenceEquals(table, Table))
        {
            return;
        }

        if (result.Success && result.Data is not null)
        {
            // Phase 12 (SEC-008): fetched before the order is shown, so the buttons come up right the first time.
            var capabilities = await _ordersApi.GetCapabilitiesAsync(orderId);
            if (!ReferenceEquals(table, Table))
            {
                return;
            }

            _caps = capabilities is { Success: true, Data: { } granted } ? granted : null;
            Order = result.Data;
            var order = result.Data;
            SeatGroupLines = order.SeatGroups.Select(SeatGroupText).ToList();
            Tickets = order.Tickets
                .OrderBy(t => t.BatchNumber)
                .ThenBy(t => t.Id)
                .Select(t => ToTicketRow(t))
                .ToList();
            Batches = order.Items
                .GroupBy(i => i.BatchNumber)
                .OrderBy(g => g.Key)
                .Select(g => new OrderBatchViewModel(
                    order.Status == OrderStatus.Draft ? "Not sent yet" : BatchTitle(order, g.Key),
                    g.Select(i => ToLine(i, CanCancelItem(order, i))).ToList()))
                .ToList();

            if (order.Bill is { } billRef)
            {
                var billRes = await _ordersApi.GetBillAsync(billRef.Id);
                BillDetail = billRes is { Success: true, Data: not null } ? billRes.Data : null;
            }
            else
            {
                BillDetail = null;
            }
        }
        else
        {
            ErrorMessage = result.Message;
        }

        RefreshCommands();
    }

    [RelayCommand]
    private void Close() => Table = null;

    [RelayCommand]
    private void Digit(string? digit)
    {
        if (digit is { Length: 1 } && char.IsAsciiDigit(digit[0]) && GuestInput.Length < MaxGuestDigits
            && !(GuestInput.Length == 0 && digit == "0"))
        {
            GuestInput += digit;
            ErrorMessage = null;
        }
    }

    [RelayCommand]
    private void Backspace()
    {
        if (GuestInput.Length > 0)
        {
            GuestInput = GuestInput[..^1];
        }
    }

    [RelayCommand]
    private void ClearInput() => GuestInput = string.Empty;

    private bool CanOccupy() => !IsBusy && ShowOccupy;

    [RelayCommand(CanExecute = nameof(CanOccupy))]
    private async Task OccupyAsync()
    {
        var table = Table;
        if (table is null || !TryGuests(out var guests))
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _floorApi.OccupyAsync(table.Id, new OccupyTableRequest { GuestCount = guests, RowVersion = table.RowVersion });
            if (result.Success && result.Data is not null)
            {
                _applyTable(result.Data);
                GuestInput = string.Empty;
                _notifications.Success($"Table {table.Code} occupied ({guests} guests).");
                return;
            }

            HandleFailure(result, "occupied");
        });
        RefreshCommands();
    }

    private bool CanSeatReservation() => !IsBusy && ShowSeatReservation;

    [RelayCommand(CanExecute = nameof(CanSeatReservation))]
    private async Task SeatReservationAsync()
    {
        var table = Table;
        if (table?.UpcomingReservation is not { } res || _reservationsApi is null)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _reservationsApi.SeatAsync(res.Id, new SeatReservationRequest { RowVersion = res.RowVersion });
            if (!result.Success)
            {
                ErrorMessage = result.Message;
                return;
            }

            // The server seats the party on real chairs in the same step (FLR-002); the table is only reloaded here. A second
            // "Occupy" would now be refused because the table is already taken.
            var current = await _floorApi.GetTableAsync(table.Id);
            if (current.Success && current.Data is not null)
            {
                _applyTable(current.Data.Table);
            }

            _notifications.Success($"Table {table.Code} seated ({res.CustomerName}, {res.PartySize} guests).");
        });
        RefreshCommands();
    }

    private bool CanRelease() => !IsBusy && ShowRelease;

    [RelayCommand(CanExecute = nameof(CanRelease))]
    private async Task ReleaseAsync()
    {
        var table = Table;
        if (table is null || !await _dialogs.ConfirmAsync(
                "Release table",
                $"Release table {table.Code}? It becomes available for new guests.",
                "Release"))
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _floorApi.ReleaseAsync(table.Id);
            if (result.Success && result.Data is not null)
            {
                _applyTable(result.Data);
                _notifications.Success($"Table {table.Code} released.");
                return;
            }

            HandleFailure(result, "released");
        });
        RefreshCommands();
    }

    private bool CanMerge() => !IsBusy && ShowMerge;

    // Opens the list of free tables to push against this one.
    [RelayCommand(CanExecute = nameof(CanMerge))]
    private void Merge()
    {
        var table = Table;
        if (table is null)
        {
            return;
        }

        MergeChoices = (_mergeCandidates?.Invoke() ?? Array.Empty<TableTileViewModel>())
            .Where(t => t.Id != table.Id && t.IsAvailable && !t.IsMerged && t.Status == TableStatus.Available)
            .OrderBy(t => t.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
        OnPropertyChanged(nameof(HasMergeChoices));
        IsMergePickerOpen = true;
    }

    [RelayCommand]
    private void CancelMerge() => IsMergePickerOpen = false;

    [RelayCommand]
    private async Task MergeWithAsync(TableTileViewModel? companion)
    {
        var table = Table;
        if (table is null || companion is null)
        {
            return;
        }

        IsMergePickerOpen = false;
        await ExecuteAsync(async () =>
        {
            var result = await _floorApi.MergeAsync(table.Id, companion.Id);
            if (result.Success)
            {
                _notifications.Success($"Table {companion.Code} merged into table {table.Code}. Orders now go on one bill.");
                await _refreshMap();
                return;
            }

            ErrorMessage = ApiFailures.Describe(result);
        });
        RefreshCommands();
    }

    private bool CanUnmerge() => !IsBusy && ShowUnmerge;

    [RelayCommand(CanExecute = nameof(CanUnmerge))]
    private async Task UnmergeAsync()
    {
        var table = Table;
        if (table is null || !await _dialogs.ConfirmAsync(
                "Unmerge table",
                $"Take table {table.Code} out of the merged party? It becomes free again.",
                "Unmerge"))
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _floorApi.UnmergeAsync(table.Id);
            if (result.Success)
            {
                _notifications.Success($"Table {table.Code} is free again.");
                await _refreshMap();
                return;
            }

            ErrorMessage = ApiFailures.Describe(result);
        });
        RefreshCommands();
    }

    private bool CanNewOrder() => !IsBusy && ShowNewOrder;

    [RelayCommand(CanExecute = nameof(CanNewOrder))]
    private async Task NewOrderAsync()
    {
        var table = Table!;
        int guests;
        if (IsSharingTable)
        {
            // UAT-01: a new customer group beside the ones seated here. It is always a new order (no order id): the builder names the free
            // chairs and the server checks them under the table lock, so two terminals cannot take the same chair.
            var draft = _drafts.Load(HotelPOS.Contracts.Drafts.DraftKey.DineInNew(_currentUserId ?? 0, table.Id));
            if (GuestInput.Length == 0)
            {
                guests = draft is { Mode: OrderBuilderMode.NewOrder } ? draft.GuestCount : 1;
            }
            else if (!TryGuests(out guests))
            {
                return;
            }

            var free = FreeChairCount;
            if (guests > free)
            {
                ErrorMessage = $"Table {table.Code} has {Plural.Count(free, "free chair")} for a new group. Seat {free} here, or choose another table.";
                return;
            }
        }
        else if (table.IsAvailable)
        {
            var draft = _drafts.Load(HotelPOS.Contracts.Drafts.DraftKey.DineInNew(_currentUserId ?? 0, table.Id));
            if (GuestInput.Length == 0 && draft is { Mode: OrderBuilderMode.NewOrder })
            {
                guests = draft.GuestCount;
            }
            else if (!TryGuests(out guests))
            {
                return;
            }
        }
        else
        {
            guests = table.GuestCount ?? 1;
        }

        await _navigation.NavigateToPageAsync<OrderBuilderViewModel>(
            new OrderBuilderContext(table.Id, table.Code, OrderBuilderMode.NewOrder, guests));
    }

    private bool CanOpenOrder() => !IsBusy && ShowOpenOrder;

    [RelayCommand(CanExecute = nameof(CanOpenOrder))]
    private Task OpenOrderAsync() =>
        _navigation.NavigateToPageAsync<OrderBuilderViewModel>(
            new OrderBuilderContext(Table!.Id, Table.Code, OrderBuilderMode.EditDraft, Order!.GuestCount, Order.Id, Order.OrderNumber));

    private bool CanAddItems() => !IsBusy && ShowAddItems;

    [RelayCommand(CanExecute = nameof(CanAddItems))]
    private Task AddItemsAsync() =>
        _navigation.NavigateToPageAsync<OrderBuilderViewModel>(
            new OrderBuilderContext(Table!.Id, Table.Code, OrderBuilderMode.AppendItems, Order!.GuestCount, Order.Id, Order.OrderNumber));

    private bool CanAddSupplemental() => !IsBusy && ShowAddSupplemental;

    [RelayCommand(CanExecute = nameof(CanAddSupplemental))]
    private Task AddSupplementalAsync() =>
        _navigation.NavigateToPageAsync<OrderBuilderViewModel>(
            new OrderBuilderContext(Table!.Id, Table.Code, OrderBuilderMode.AppendItems, Order!.GuestCount, Order.Id, Order.OrderNumber));

    private bool CanWithdrawBill() => !IsBusy && ShowWithdrawBill;

    [RelayCommand(CanExecute = nameof(CanWithdrawBill))]
    private async Task WithdrawBillAsync()
    {
        var order = Order!;
        var reason = await _dialogs.PromptAsync(
            $"Withdraw the bill request of order #{order.OrderNumber}",
            "Why is the bill request withdrawn? The bill is voided and items can be added again.",
            "Withdraw bill request");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.WithdrawBillAsync(order.Id, new WithdrawBillRequest { Reason = reason.Trim(), RowVersion = order.RowVersion }, Guid.NewGuid());
            if (result.Success)
            {
                _notifications.Success($"Bill request for order #{order.OrderNumber} withdrawn. Items can be added again.");
                await _refreshMap();
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    private bool CanCancelOrder() => !IsBusy && ShowCancelOrder;

    [RelayCommand(CanExecute = nameof(CanCancelOrder))]
    private async Task CancelOrderAsync()
    {
        var order = Order!;
        var reason = await _dialogs.PromptAsync(
            $"Cancel order #{order.OrderNumber}",
            "Why is the order cancelled? (Required once the kitchen has started.)",
            "Cancel order");
        if (reason is null)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.CancelAsync(order.Id, new CancelOrderRequest { Reason = reason });
            if (result.Success)
            {
                if (order.TableId is { } tid)
                {
                    _drafts.TryDelete(HotelPOS.Contracts.Drafts.DraftKey.DineInAppend(_currentUserId ?? 0, tid, order.Id));
                }
                _notifications.Success($"Order #{order.OrderNumber} cancelled.");
                await _refreshMap();
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    private bool CanServe() => !IsBusy && ShowServe;

    [RelayCommand(CanExecute = nameof(CanServe))]
    private async Task ServeAsync()
    {
        var order = Order!;
        await ExecuteAsync(async () =>
        {
            var readyIds = order.Tickets.Where(t => t.Status == KitchenOrderStatus.Ready).Select(t => t.Id).ToList();
            var result = readyIds.Count == 0 ? await _ordersApi.ServeAsync(order.Id) : await _ordersApi.ServeAsync(order.Id, readyIds);
            if (result.Success)
            {
                _notifications.Success($"Order #{order.OrderNumber} served.");
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    [RelayCommand]
    private async Task ConfirmPickupAsync(OrderTicketRowViewModel? ticketRow)
    {
        if (ticketRow is null || IsBusy || !ticketRow.CanConfirmPickup)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.ConfirmTicketPickupAsync(ticketRow.Ticket.Id);
            if (result.Success)
            {
                _notifications.Success($"Pickup confirmed for {ticketRow.Ticket.TicketNumber}.");
                await _refreshMap();
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    private bool CanMarkDeparted() => !IsBusy && ShowMarkDeparted;

    [RelayCommand(CanExecute = nameof(CanMarkDeparted))]
    private async Task MarkDepartedAsync()
    {
        var order = Order!;
        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.MarkDepartedAsync(order.Id);
            if (result.Success)
            {
                _notifications.Success($"Order #{order.OrderNumber}: guests marked as departed.");
                await _refreshMap();
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    // A guest of the group got up and left: their chair goes free, the rest of the group stays (FLR-011).
    [RelayCommand]
    private async Task ReleaseChairAsync(ChairChipViewModel? chip)
    {
        if (chip is not { CanRelease: true } || Order is not { } order || IsBusy)
        {
            return;
        }

        await ExecuteAsync(async () =>
        {
            var request = new ChangeOrderChairsRequest { RemoveChairIds = new[] { chip.ChairId }, Reason = ChairReleaseReason.Left, RowVersion = order.RowVersion };
            var result = await _ordersApi.ChangeChairsAsync(order.Id, request);
            if (result.Success)
            {
                _notifications.Success($"{chip.Label} released.");
                await _refreshMap();
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    private bool CanMarkChairsClean() => !IsBusy && ShowCleanChairs;

    [RelayCommand(CanExecute = nameof(CanMarkChairsClean))]
    private async Task MarkChairsCleanAsync()
    {
        var table = Table!;
        var ids = table.Chairs.Where(c => c.Status == ChairStatus.Cleaning).Select(c => c.Id).ToList();
        await ExecuteAsync(async () =>
        {
            var result = await _floorApi.MarkChairsCleanAsync(table.Id, new MarkChairsCleanRequest { ChairIds = ids });
            if (result.Success && result.Data is not null)
            {
                _applyTable(result.Data);
                _notifications.Success($"Chairs of {table.Code} marked clean.");
                return;
            }

            HandleFailure(result, "marked clean");
        });
        RefreshCommands();
    }

    // Tapping a chair opens the group the server named for it (own group, or any group for a manager or cashier); another waiter's chair
    // only says whose bill it is (Phase 2B masking).
    [RelayCommand]
    private async Task TapChairAsync(ChairChipViewModel? chip)
    {
        if (chip is null)
        {
            return;
        }

        var tap = ChairTapRouting.For(chip.Chair, Order?.Id);
        if (tap.Kind == ChairTapKind.Info && tap.Message is { } message)
        {
            _notifications.Info(message);
        }
        else if (tap.Kind == ChairTapKind.OpenGroup && tap.OrderId is { } orderId)
        {
            _selectedGroupOrderId = orderId;
            SelectedGroupLetter = chip.BillLetter;
            await ReloadOrderAsync();
        }
    }

    private bool CanRequestBill() => !IsBusy && ShowRequestBill;

    [RelayCommand(CanExecute = nameof(CanRequestBill))]
    private async Task RequestBillAsync()
    {
        var order = Order!;

        // Guests seated apart (seats 1 and 2, seat 3, seat 4): offer a bill for each group, so the cashier has them ready.
        var seatGroups = order.Items.Where(i => i.Status != OrderItemStatus.Cancelled)
            .Select(i => string.IsNullOrWhiteSpace(i.SeatCode) ? string.Empty : i.SeatCode!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var splitBySeat = false;
        if (seatGroups.Count >= 2 && _billRequestKey is null)
        {
            splitBySeat = await _dialogs.ConfirmAsync(
                "Separate bills?",
                $"This table ordered for {seatGroups.Count} seat groups ({string.Join(", ", seatGroups.Select(s => s.Length == 0 ? "whole table" : s))}). Give each its own bill?",
                "Separate bills",
                "One bill");
        }

        await ExecuteAsync(async () =>
        {
            // The key survives a lost response, so pressing again cannot create a second bill.
            _billRequestKey ??= Guid.NewGuid();
            var result = await _ordersApi.RequestBillAsync(order.Id, _billRequestKey.Value, default, splitBySeat);
            if (!result.IsConnectionFailure)
            {
                _billRequestKey = null;
            }

            if (result.Success && result.Data is not null)
            {
                _notifications.Success($"Bill for table {result.Data.TableCode} sent to the counter ({Money.Format(result.Data.GrandTotal)}).");
            }
            else
            {
                ErrorMessage = result.IsConnectionFailure
                    ? "Could not confirm the bill request. Check the connection and press REQUEST BILL again."
                    : ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    public bool CanPreviewOrPrintBill => Order?.Bill is not null && _printer is not null;

    [RelayCommand]
    private Task PreviewPrePaymentBillAsync() =>
        Order?.Bill is { } bill && _printer is not null
            ? _printer.PreviewAsync(PrintDocumentType.Invoice, bill.Id, ModuleRegistry.Tables)
            : Task.CompletedTask;

    [RelayCommand]
    private Task PrintPrePaymentBillAsync() =>
        Order?.Bill is { } bill && _printer is not null
            ? _printer.PrintAsync(PrintDocumentType.Invoice, bill.Id)
            : Task.CompletedTask;

    [RelayCommand]
    private async Task CancelItemAsync(OrderLineViewModel? line)
    {
        var order = Order;
        if (line is null || order is null || !line.CanCancel)
        {
            return;
        }

        if (line.StartedInKitchen)
        {
            // A dish the kitchen has started is always written off (BD-21), so there is nothing to choose.
            var startedReason = await _dialogs.PromptAsync("Cancel item", $"Cancel {line.Text}? Enter the reason for the kitchen.", "Cancel item", cancelText: "Keep item");
            if (startedReason is null)
            {
                return;
            }

            await AmendAsync(order, line, new AmendItemRequest { Kind = AmendKind.Cancel, Reason = startedReason.Trim() }, $"{line.Text} cancelled.");
            return;
        }

        // STK-002: not started yet, so the portion can go back on the kitchen count or be written off. The server ignores the choice for a
        // dish that is not counted, so one prompt serves every line (the order line does not say whether its dish is counted).
        var answer = await _dialogs.PromptTwoWayAsync("Cancel item",
            $"Cancel {line.Text}? Enter the reason for the kitchen. If this dish is counted in the kitchen stock, say what happens to the portion.",
            "Return to kitchen stock", "Waste", cancelText: "Keep item");
        if (answer is not { } choice)
        {
            return;
        }

        var reason = choice.Reason;
        var disposition = choice.Second ? StockDisposition.Waste : StockDisposition.Restock;
        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.CancelItemAsync(order.Id, line.ItemId, new CancelOrderItemRequest { Reason = reason, Disposition = disposition });
            if (result.Success)
            {
                _notifications.Success($"{line.Text} cancelled.");
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    // ORD-007: make fewer of a line the kitchen already has; the station prints "MAKE n (was m)".
    [RelayCommand]
    private async Task ReduceItemAsync(OrderLineViewModel? line)
    {
        var order = Order;
        if (line is null || order is null || !line.CanReduce)
        {
            return;
        }

        var typed = await _dialogs.PromptAsync("Make fewer", $"{line.Text}: how many should the kitchen make now (1 to {line.Quantity - 1})?", "Next", cancelText: "Keep as is");
        if (!int.TryParse(typed?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var quantity) || quantity < 1 || quantity >= line.Quantity)
        {
            return;
        }

        var reason = await _dialogs.PromptAsync("Make fewer", $"Why does {line.Text} change? The kitchen sees this on the AMEND slip.", "Tell the kitchen", cancelText: "Keep as is");
        if (reason is null)
        {
            return;
        }

        await AmendAsync(order, line, new AmendItemRequest { Kind = AmendKind.QtyReduce, NewQuantity = quantity, Reason = reason.Trim() }, $"{line.Text}: the kitchen will make {quantity}.");
    }

    // ORD-007: correct the note of a line (for example "no onion"); the station prints the new note.
    [RelayCommand]
    private async Task EditItemNoteAsync(OrderLineViewModel? line)
    {
        var order = Order;
        if (line is null || order is null || !line.CanEditNote)
        {
            return;
        }

        var note = await _dialogs.PromptAsync("Change note", $"New note for the kitchen on {line.Text} (empty clears it):", "Tell the kitchen", cancelText: "Keep as is");
        if (note is null)
        {
            return;
        }

        await AmendAsync(order, line, new AmendItemRequest { Kind = AmendKind.NoteFix, NewNote = note.Trim(), Reason = "Note corrected" }, $"{line.Text}: note sent to the kitchen.");
    }

    // One amend call; a refusal that needs a manager asks for the approval once and sends the same change again.
    private async Task AmendAsync(OrderDetailDto order, OrderLineViewModel line, AmendItemRequest request, string successMessage)
    {
        if (!_isManager && request.Kind is AmendKind.Cancel or AmendKind.QtyReduce && line.StartedInKitchen)
        {
            var approval = await _dialogs.RequestApprovalAsync("Manager approval", $"{line.Text} is already being cooked. A manager must approve changing it.");
            if (approval is null)
            {
                return;
            }

            request = request with { Approval = approval };
        }

        await ExecuteAsync(async () =>
        {
            var result = await _ordersApi.AmendItemAsync(order.Id, line.ItemId, request);
            if (result.Success)
            {
                _notifications.Success(successMessage);
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        });
        await ReloadOrderAsync();
    }

    protected override void OnBusyChanged() => RefreshCommands();

    // Phase 8: a dish the kitchen has started (Preparing or Ready) can still be cancelled through the amend route: a reason and a
    // manager approval (unless the user is a manager), the food is written off and the station prints a CANCEL slip.
    private bool CanCancelItem(OrderDetailDto order, OrderItemDto item) => order.CanModify && item.Status == OrderItemStatus.Sent
        && item.TicketStatus is KitchenOrderStatus.New or KitchenOrderStatus.Accepted or KitchenOrderStatus.Preparing or KitchenOrderStatus.Ready;

    private OrderTicketRowViewModel ToTicketRow(OrderTicketDto ticket)
    {
        var seat = string.IsNullOrWhiteSpace(ticket.SeatCode) ? string.Empty : $" · Seat {ticket.SeatCode}";
        var status = ticket.Status switch
        {
            KitchenOrderStatus.Ready => "Waiting for pickup",
            KitchenOrderStatus.Completed => "Picked",
            KitchenOrderStatus.Accepted => "Preparing",
            _ => ticket.Status.ToString(),
        };
        return new OrderTicketRowViewModel(
            ticket,
            $"{ticket.TicketNumber} · {ticket.StationCode}{seat}",
            status,
            ticket.Status == KitchenOrderStatus.Ready,
            ticket.Status == KitchenOrderStatus.Completed,
            _canConfirmPickup && ticket.Status == KitchenOrderStatus.Ready);
    }

    private static string TicketStatusWord(KitchenOrderStatus status) => status switch
    {
        KitchenOrderStatus.Completed => "Picked",
        KitchenOrderStatus.Ready => "Ready for pickup",
        _ => status.ToString(),
    };

    private static string BatchTitle(OrderDetailDto order, int batch)
    {
        var tickets = order.Tickets.Where(t => t.BatchNumber == batch).ToList();
        var states = tickets.Count == 1
            ? TicketStatusWord(tickets[0].Status)
            : string.Join(" · ", tickets.Select(t => $"{t.StationCode} {TicketStatusWord(t.Status)}"));
        return tickets.Count == 0 ? $"Batch {batch}" : $"Batch {batch} · {states}";
    }

    private bool TryGuests(out int guests)
    {
        if (int.TryParse(GuestInput, out guests) && guests is >= FloorLimits.MinGuests and <= FloorLimits.MaxGuests)
        {
            // Client UAT 2026-12-09 (merged tables): joined tables seat their party together - T05 (4) + T06 (6) take ten guests. Only the
            // table's own seats were counted, so ten guests on two empty joined tables were refused.
            var members = MemberTables;
            var capacity = members.Count > 1 ? members.Sum(t => t.Capacity) : Table?.Capacity ?? 0;
            if (Table is { IsAvailable: true } free && guests > capacity)
            {
                ErrorMessage = members.Count > 1
                    ? $"Tables {string.Join(" + ", members.Select(t => t.Code))} seat {capacity}. Seat {capacity} guests, or join another table for the rest."
                    : $"Table {free.Code} has {free.Capacity} seats. Seat {free.Capacity} guests, then merge another table for the rest.";
                return false;
            }

            return true;
        }

        ErrorMessage = "Enter the number of guests on the keypad.";
        return false;
    }

    private void RefreshCommands()
    {
        SeatReservationCommand.NotifyCanExecuteChanged();
        ServeCommand.NotifyCanExecuteChanged();
        RequestBillCommand.NotifyCanExecuteChanged();
        foreach (var name in new[] { nameof(ShowSeatReservation), nameof(ShowServe), nameof(ShowRequestBill), nameof(ShowOccupy), nameof(ShowRelease), nameof(ShowMerge), nameof(ShowUnmerge), nameof(ShowNewOrder), nameof(ShowOpenOrder), nameof(ShowAddItems), nameof(ShowWithdrawBill), nameof(ShowAddSupplemental), nameof(ShowCancelOrder), nameof(NewOrderText), nameof(ShowMarkDeparted), nameof(ShowReleaseChair), nameof(ShowCleanChairs), nameof(ChairChips), nameof(ShowCombine), nameof(ShowKeypad), nameof(GroupChoices), nameof(HasGroupChoices), nameof(ShowAddGuests), nameof(AddGuestsText), nameof(GroupSummaryText), nameof(HasGroupSummary) })
        {
            OnPropertyChanged(name);
        }

        RaiseAddGuestsReadouts();

        OccupyCommand.NotifyCanExecuteChanged();
        ReleaseCommand.NotifyCanExecuteChanged();
        MergeCommand.NotifyCanExecuteChanged();
        UnmergeCommand.NotifyCanExecuteChanged();
        NewOrderCommand.NotifyCanExecuteChanged();
        OpenOrderCommand.NotifyCanExecuteChanged();
        AddItemsCommand.NotifyCanExecuteChanged();
        WithdrawBillCommand.NotifyCanExecuteChanged();
        AddSupplementalCommand.NotifyCanExecuteChanged();
        CancelOrderCommand.NotifyCanExecuteChanged();
        MarkDepartedCommand.NotifyCanExecuteChanged();
        MarkChairsCleanCommand.NotifyCanExecuteChanged();
        OpenAddGuestsCommand.NotifyCanExecuteChanged();
        ConfirmAddGuestsCommand.NotifyCanExecuteChanged();
    }

    private static OrderLineViewModel ToLine(OrderItemDto item, bool canCancel) => new(
        item.Id,
        $"{item.Quantity} × {item.DisplayName}",
        string.Join(" · ", (string.IsNullOrWhiteSpace(item.SeatCode) ? Array.Empty<string>() : new[] { $"Seat {item.SeatCode}" })
            .Concat(item.Modifiers.Select(m => m.Name))
            .Concat(item.Notes is null ? Array.Empty<string>() : new[] { $"“{item.Notes}”" })),
        item.LineTotal.ToString("N2", CultureInfo.CurrentCulture),
        item.Status == OrderItemStatus.Cancelled,
        canCancel,
        item.Quantity,
        item.TicketStatus,
        item.Notes);

    private void HandleFailure(ApiResult<TableDto> result, string action)
    {
        if (result.IsConnectionFailure)
        {
            ErrorMessage = $"Connection unavailable. The table may not have been {action}; its status will refresh when the connection is back.";
            return;
        }

        if (result.HasError(ErrorCodes.ConcurrencyConflict) || result.HasError(ErrorCodes.TableNotAvailable)
            || result.HasError(ErrorCodes.InvalidStateTransition))
        {
            if (result.Data is not null)
            {
                _applyTable(result.Data);
            }
            else
            {
                _ = _refreshMap();
            }

            ErrorMessage = ChangedByAnotherTerminal;
            return;
        }

        ErrorMessage = result.Message;
    }
}
