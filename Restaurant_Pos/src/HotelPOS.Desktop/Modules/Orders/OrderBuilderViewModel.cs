using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Menu;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Contracts.Security;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Menu;
using HotelPOS.Desktop.Services.Navigation;
using System.Text.Json;
using HotelPOS.Contracts.Drafts;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Orders;

public sealed record OrderBuilderContext(
    int? TableId,
    string TableCode,
    OrderBuilderMode Mode,
    int GuestCount,
    int? OrderId = null,
    int? OrderNumber = null,
    OrderType OrderType = OrderType.DineIn,
    Guid? DraftId = null,
    bool QuickBill = false);

public sealed partial class MenuTileViewModel : ObservableObject
{
    public MenuTileViewModel(MenuEntryDto item, string priceText)
    {
        Item = item;
        PriceText = priceText;
    }

    public MenuEntryDto Item { get; }

    public string Name => Item.Name;

    public string PriceText { get; }

    public bool IsSoldOut => !Item.IsAvailable;

    // Phase 9 gap (BIL-009 / BD-18): an item that needs no kitchen (bottled water, packed food) makes no KOT; the tile says so. Not shown in Quick bill,
    // where every item is like that.
    public bool ShowNoKitchen { get; init; }

    // What is left of a counted item, as the waiter and cashier read it on the tile ("Only 4 left" when it is running low).
    public StockStatus StockState => StockStatusRules.For(Item.StockMode, Item.StockRemaining, Item.IsAvailable, Item.ReorderLevel);

    public bool ShowLowStock => StockState == StockStatus.Low;

    public bool ShowStockCount => StockState == StockStatus.Available && Item.StockRemaining is not null;

    public string StockCountText => Item.StockRemaining is { } left
        ? (Item.StockMode == StockTrackingMode.Approximate ? $"About {left} left" : StockState == StockStatus.Low ? $"Only {left} left" : $"{left} left")
        : string.Empty;

    public bool HasModifiers => Item.ModifierGroupIds.Count > 0;

    // An item sold in several portions: its tile opens the picker with the Portion group first.
    public bool HasPortions => Item.Portions.Count > 1;

    public string PortionsText => HasPortions ? $"{Item.Portions.Count} portions" : string.Empty;

    // Set once the tile has asked for its picture, so rebuilding the list never asks twice.
    public bool ImageRequested { get; set; }

    // Presentation only (Phase 17): the cached picture file for the tile, loaded after the tile is shown.
    [ObservableProperty]
    private string? _imageFile;

    // Favourites (Phase 20.7): pinned on this terminal; the tile's star shows it.
    [ObservableProperty]
    private bool _isPinned;
}

public sealed partial class OrderBuilderViewModel : ViewModelBase, INavigationAware, IRefreshable
{
    // Pseudo-category id of the "Favourites" chip (never a real category id).
    public const int FavouritesCategoryId = -1;

    // Pseudo-category of the "Frequent" chip: the floor's most ordered dishes of the last days (server list, Phase 7 WT3).
    public const int FrequentCategoryId = -2;

    public const string FrequentName = "Frequent";

    private List<int> _frequentIds = new();

    public const string FavouritesName = "★ Favourites";

    // How many most-ordered items the Favourites chip adds after the pinned ones, and how many counters we keep.
    public const int MostOrderedCount = 8;

    public const int MaxTrackedItems = 200;

        public static readonly IReadOnlyList<string> QuickNotes = new[]
    {
        "Less spicy", "Extra spicy", "No onion", "No garlic", "Less oil", "Jain",
    };

    private readonly IMenuCache _menuCache;
    private readonly IFloorApi? _floorApi;
    private readonly IOrdersApi _ordersApi;
    private readonly ISystemApi _systemApi;
    private readonly ILocalDraftStore _drafts;
    private readonly IOrderSubmitter _submitter;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;
    private readonly IUserPreferences _preferences;
    private readonly IBillingApi? _billingApi;
    private readonly IAuthSession? _session;
    private OrderBuilderContext _context = new(0, string.Empty, OrderBuilderMode.NewOrder, 1);
    private string _orderRowVersion = string.Empty;
    private bool _chairsCustomized;
    private bool _settingChairs;
    private Guid? _pendingKey;
    // Which unsent draft this screen is (DRF-001/004/007): a takeaway or delivery draft is found again by DraftId, a new one gets its own.
    private Guid _localId = Guid.NewGuid();
    private bool _justRestored;
    private string? _tableStamp;
    private string? _draftStamp;
    private string? _pendingRequest;
    private bool _pendingIsAppend;
    private PendingSendKind _pendingKind;
    private string? _lastError;
    private bool _slotBusyWarned;
    private string _currency = string.Empty;
    // Nothing is saved until the stored draft has been restored, or opening the page would overwrite it.
    private bool _restoring = true;

    public OrderBuilderViewModel(
        IMenuCache menuCache,
        IOrdersApi ordersApi,
        ISystemApi systemApi,
        ILocalDraftStore drafts,
        IOrderSubmitter submitter,
        INavigationService navigation,
        IDialogService dialogs,
        INotificationService notifications,
        IUserPreferences preferences,
        IFloorApi? floorApi = null,
        IBillingApi? billingApi = null,
        IAuthSession? session = null)
    {
        _floorApi = floorApi;
        _billingApi = billingApi;
        _session = session;
        _menuCache = menuCache;
        _ordersApi = ordersApi;
        _systemApi = systemApi;
        _drafts = drafts;
        _submitter = submitter;
        _navigation = navigation;
        _dialogs = dialogs;
        _notifications = notifications;
        _preferences = preferences;
        Cart.CollectionChanged += (_, _) => OnCartChanged();
    }

    public ObservableCollection<MenuCategoryDto> Categories { get; } = new();

    public HotelPOS.Desktop.Controls.RangeObservableCollection<MenuTileViewModel> Items { get; } = new();

    // PF4: the cards already built, by dish id, reused while the dish is unchanged.
    private readonly Dictionary<int, MenuTileViewModel> _tiles = new();

    public ObservableCollection<CartItemViewModel> Cart { get; } = new();

    public IReadOnlyList<string> Notes => QuickNotes;

    [ObservableProperty]
    private MenuCategoryDto? _selectedCategory;

    // Search-as-you-type over item name and code, across the whole menu (Phase 20.7).
    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GuestText), nameof(GuestInputText))]
    private int _guestCount = 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand), nameof(SaveDraftCommand), nameof(BillAndSendCommand))]
    private bool _isSending;

    [ObservableProperty]
    private string? _connectionBanner;

    [ObservableProperty]
    private ModifierPickerViewModel? _picker;

    [ObservableProperty]
    private CartItemViewModel? _noteTarget;

    [ObservableProperty]
    private string _noteText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(IsDelivery), nameof(IsTakeaway), nameof(IsDineIn), nameof(CanChangeGuests), nameof(BillOnSend), nameof(CanBillAndSend), nameof(SendText), nameof(IsPackedOrder), nameof(ShowParcelControls), nameof(ShowForTable))]
    private OrderType _orderType = OrderType.DineIn;

    // A draft moved from the pre-Phase 6 format: "Recovered draft - check before sending" until the waiter changes the items or sends.
    [ObservableProperty]
    private bool _draftNeedsReview;

    private int DraftUserId => _session?.User?.Id ?? 0;

    private DraftKey CurrentDraftKey =>
        _context.OrderId is { } orderId ? DraftKey.DineInAppend(DraftUserId, _context.TableId, orderId)
        : OrderType == OrderType.Takeaway ? DraftKey.Takeaway(DraftUserId, _localId)
        : OrderType == OrderType.Delivery ? DraftKey.Delivery(DraftUserId, _localId)
        : DraftKey.DineInNew(DraftUserId, _context.TableId ?? 0);

    [ObservableProperty]
    private string _customerName = string.Empty;

    [ObservableProperty]
    private string _customerPhone = string.Empty;

    [ObservableProperty]
    private string _deliveryAddress = string.Empty;

    [ObservableProperty]
    private string _deliveryNotes = string.Empty;

    [ObservableProperty]
    private bool _isDeliveryDetailsOpen;

    public const string WholeTable = "Whole table";

    // Seats of the table (and of any table merged into it): "4A".."4D". The captain picks one before tapping dishes.
    public ObservableCollection<string> SeatChoices { get; } = new() { WholeTable };

    [ObservableProperty]
    private string _selectedSeat = WholeTable;

    // While on, every dish tapped is added as a parcel (packed to take away, with its packaging charge).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ParcelModeText))]
    private bool _isParcelMode;

    public string ParcelModeText => IsParcelMode ? "PARCEL ✓ ON" : "PARCEL";

    [RelayCommand]
    private void ToggleParcelMode() => IsParcelMode = !IsParcelMode;

    // Seats offered = the guests the waiter entered (2 guests at a 4-seater: seats A and B), never more than the table has.
    public bool HasSeats => SeatPicks.Count > 1;

    private List<string> _allSeatCodes = new();

    // The seats listed belong to more than one table (joined tables): each chip names its table.
    private int _seatTableCount = 1;

    // The admin sets a table's seats (and merged tables add theirs): that is as many guests as can sit. With real chairs, the chairs
    // this party may hold (free ones on every joined table, plus its own when a held order is edited) are the limit.
    private int MaxGuests => !IsDineIn ? 99
        : ShowChairPicker ? Math.Max(1, ChairPicks.Count(c => c.IsSelectable))
        : _allSeatCodes.Count > 0 ? _allSeatCodes.Count : 99;

    private string TooManyGuestsText => ShowChairPicker
        ? $"{Plural.Count(MaxGuests, "chair")} can be given to this party. Merge another table for a bigger party."
        : $"This table has {MaxGuests} seats. Merge another table for a bigger party.";

    private void RebuildSeatPicks()
    {
        if (_allSeatCodes.Count == 0)
        {
            return;
        }

        var keep = SeatPicks.Where(p => p.IsOn).Select(p => p.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shown = _allSeatCodes.Take(Math.Clamp(GuestCount, 1, _allSeatCodes.Count)).ToList();
        SeatPicks.Clear();
        foreach (var seat in shown)
        {
            var pick = new SeatPickViewModel(seat, _seatTableCount > 1) { IsOn = keep.Contains(seat) };
            pick.PropertyChanged += (sender, args) =>
            {
                if (args.PropertyName == nameof(SeatPickViewModel.IsOn))
                {
                    OnSeatPickChanged(sender as SeatPickViewModel);
                }
            };
            SeatPicks.Add(pick);
        }

        RefreshSeatOwners();
        OnSeatPickChanged();
        OnPropertyChanged(nameof(HasSeats));
    }

    public bool HasForTableChoices => ForTableChoices.Count > 1;

    public bool ShowForTable => IsTakeaway && Mode == OrderBuilderMode.NewOrder && HasForTableChoices;

    private string? SeatForNewLine => SelectedSeat == WholeTable ? null : SelectedSeat;

    // The seat chips: tap one seat and the next dishes are for it. None tapped means the whole table.
    public ObservableCollection<SeatPickViewModel> SeatPicks { get; } = new();

    public bool IsWholeTable => SeatPicks.All(p => !p.IsOn);

    [RelayCommand]
    private void ClearSeatPicks()
    {
        foreach (var pick in SeatPicks)
        {
            pick.IsOn = false;
        }
    }

    private bool _adjustingSeats;

    // The seat groups of dishes already sent for this order (loaded when dishes are added to it).
    private IReadOnlyList<string> _serverSeatGroups = Array.Empty<string>();

    // Tapping a seat chip toggles it on or off (supports multi-seat selection).
    // Tapping a chair of an existing multi-seat group ("T01C+D") toggles that whole group.
    private void OnSeatPickChanged(SeatPickViewModel? changed = null)
    {
        if (_adjustingSeats)
        {
            return;
        }

        _adjustingSeats = true;
        try
        {
            if (changed is not null)
            {
                if (changed.IsOn)
                {
                    if (changed.OwnerGroup is { } owner)
                    {
                        foreach (var pick in SeatPicks.Where(p => p.OwnerGroup == owner))
                        {
                            pick.IsOn = true;
                        }
                    }
                }
                else if (changed.OwnerGroup is { } offGroup)
                {
                    foreach (var pick in SeatPicks.Where(p => p.OwnerGroup == offGroup))
                    {
                        pick.IsOn = false;
                    }
                }
            }
        }
        finally
        {
            _adjustingSeats = false;
        }

        var on = SeatPicks.Where(p => p.IsOn).Select(p => p.Code).ToList();
        SelectedSeat = on.Count == 0 ? WholeTable : SeatSelection.Join(on);
        OnPropertyChanged(nameof(IsWholeTable));
        RaiseChairSummary();
    }

    // ---- Client UAT 2026-12-11: compact customer summary ---------------------------------------------------------------------------
    // With 8-16 guests (or joined tables) the seating chips and the serving chips wrapped into many rows above the menu and left the
    // dishes almost no room. The screen now keeps one compact summary ("T01 + T02 | Bill A | 8 guests" / "Serve to: T01 Seat 1, …") and
    // the chips live in a height-capped panel opened with Change chairs. Presentation only: seating and serving work exactly as before.
    private IReadOnlyList<string> _groupTableCodes = Array.Empty<string>();
    private string? _summaryBillLetter;

    [ObservableProperty]
    private bool _isChairPanelOpen;

    // Shown for a dine-in table that has chairs to seat or seats to serve to.
    public bool ShowChairSummary => IsDineIn && (ShowChairPicker || HasSeats);

    public string SeatingSummaryText
    {
        get
        {
            var tables = _groupTableCodes.Count > 1 ? string.Join(" + ", _groupTableCodes) : _context.TableCode;
            var parts = new List<string> { _groupTableCodes.Count > 1 ? $"Tables {tables}" : $"Table {tables}" };
            if ((ExistingOrder?.BillLetter ?? _summaryBillLetter) is { Length: > 0 } letter)
            {
                parts.Add($"Bill {letter}");
            }

            parts.Add(GuestText);
            if (ShowChairPicker)
            {
                var picked = ChairPicks.Where(c => c.IsSelected).Select(c => c.Label).ToList();
                parts.Add(picked.Count == 0 ? "No chairs picked" : $"Chairs {string.Join(", ", picked)}");
            }

            return string.Join(" | ", parts);
        }
    }

    public string ServingSummaryText
    {
        get
        {
            var on = SeatPicks.Where(p => p.IsOn).Select(p => p.SeatName).ToList();
            return on.Count == 0 ? "Serve to: Whole party" : $"Serve to: {string.Join(", ", on)}";
        }
    }

    public string ChairPanelToggleText => IsChairPanelOpen ? "Done" : "Change chairs";

    partial void OnIsChairPanelOpenChanged(bool value) => OnPropertyChanged(nameof(ChairPanelToggleText));

    [RelayCommand]
    private void ToggleChairPanel() => IsChairPanelOpen = !IsChairPanelOpen;

    private void RaiseChairSummary()
    {
        OnPropertyChanged(nameof(SeatingSummaryText));
        OnPropertyChanged(nameof(ServingSummaryText));
        OnPropertyChanged(nameof(ShowChairSummary));
    }

    // Marks every seat with the group it already belongs to, from the cart and from the dishes already on the order.
    private void RefreshSeatOwners()
    {
        var owner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in _serverSeatGroups.Concat(Cart.Select(c => c.SeatCode ?? string.Empty)).Where(g => !string.IsNullOrWhiteSpace(g)))
        {
            var group = SeatSelection.Join(SeatSelection.Parse(raw));
            foreach (var seat in SeatSelection.Parse(group))
            {
                owner.TryAdd(seat, group);
            }
        }

        _adjustingSeats = true;
        try
        {
            foreach (var pick in SeatPicks)
            {
                pick.OwnerGroup = owner.GetValueOrDefault(pick.Code);
            }
        }
        finally
        {
            _adjustingSeats = false;
        }
    }

    // Takeaway for a table already dining: the kitchen sees which table the parcel belongs to.
    public ObservableCollection<string> ForTableChoices { get; } = new();

    [ObservableProperty]
    private string? _forTable;

    public const string NoTable = "No table";

    // A takeaway or delivery is packed to go: every dish is a parcel, so the Parcel switches are not offered.
    public bool IsPackedOrder => OrderType != OrderType.DineIn;
    public bool ShowParcelControls => !IsPackedOrder;

    partial void OnOrderTypeChanged(OrderType value)
    {
        if (value == OrderType.DineIn)
        {
            return;
        }

        foreach (var line in Cart.Where(c => !c.IsParcel))
        {
            line.IsParcel = true;
        }
    }

    public bool IsDineIn => OrderType == OrderType.DineIn;
    public bool IsTakeaway => OrderType == OrderType.Takeaway;
    public bool IsDelivery => OrderType == OrderType.Delivery;

    public bool IsDeliveryComplete =>
        !string.IsNullOrWhiteSpace(CustomerName) &&
        !string.IsNullOrWhiteSpace(CustomerPhone) &&
        !string.IsNullOrWhiteSpace(DeliveryAddress);

    public string DeliverySummaryText => IsDeliveryComplete
        ? $"{CustomerName} · {CustomerPhone}"
        : "Add delivery details *";

    [RelayCommand]
    private void SelectOrderType(string? typeName)
    {
        if (Enum.TryParse<OrderType>(typeName, true, out var type))
        {
            OrderType = type;
            if (type == OrderType.Delivery && !IsDeliveryComplete)
            {
                IsDeliveryDetailsOpen = true;
            }
        }
    }

    // UAT-03/05: "Delivery · Priya · 98765 43210 · 12 Gandhi Road" above the items being added to a delivery that exists.
    public string AppendCustomerText => IsAppendMode && IsDelivery
        ? string.Join(" · ", new[] { "Delivery", CustomerName, CustomerPhone, DeliveryAddress }.Where(s => !string.IsNullOrWhiteSpace(s)))
        : string.Empty;

    public bool ShowAppendCustomer => AppendCustomerText.Length > 0;

    // Where a takeaway or delivery goes back to: the Orders screen on this order for managers, My Orders for the rest.
    private bool CanOpenOrdersScreen => _session?.User?.Roles.Any(r => r is Roles.Admin or Roles.Manager) == true;

    private Task GoToTablelessHomeAsync(int? orderId) => CanOpenOrdersScreen
        ? _navigation.NavigateToAsync(ModuleRegistry.Orders, orderId is { } id ? new OrderFocus(id) : null)
        : _navigation.NavigateToAsync(ModuleRegistry.MyOrders);

    [RelayCommand]
    private void OpenDeliveryDetails() => IsDeliveryDetailsOpen = true;

    [RelayCommand]
    private void CloseDeliveryDetails()
    {
        IsDeliveryDetailsOpen = false;
        OnPropertyChanged(nameof(DeliverySummaryText));
    }

    // The chairs of the table a new dine-in order is for (Phase 4): the group holds real chairs. Occupied, paid-seated, reserved and
    // cleaning chairs show their state and cannot be chosen. Free chairs equal to the guest count are preselected.
    public ObservableCollection<ChairPickViewModel> ChairPicks { get; } = new();

    // Client UAT 2026-12-09 (merged tables): also while a held (draft) dine-in order is edited, so more guests take real chairs (on any joined table) and the
    // change is saved with the order, not only shown as a number. Adding dishes to a sent order never touches chairs: Add guests on the
    // table screen does that, so an ordinary Continue order cannot take chairs by surprise.
    public bool ShowChairPicker => OrderType == OrderType.DineIn && ChairPicks.Count > 0
        && (Mode == OrderBuilderMode.NewOrder ? _context.OrderId is null : Mode == OrderBuilderMode.EditDraft);

    public string ChairPickerHint => Mode == OrderBuilderMode.EditDraft
        ? "This order's chairs are ticked. Tick free chairs to seat more guests on this bill; untick a chair to give it back."
        : ChairPicks.Any(c => !c.IsSelectable)
        ? "Other guests sit at this table. Pick this party's chairs; taken ones are greyed."
        : _seatTableCount > 1
        ? "Joined tables: pick this party's chairs on any of them. Unpicked chairs stay free."
        : "Pick this party's chairs, or leave the preselected ones.";

    // The chairs the held order had on the server when this screen opened (EditDraft); the save sends only the difference.
    private IReadOnlyList<int> _serverChairIds = Array.Empty<int>();

    public OrderBuilderMode Mode => _context.Mode;

    public bool IsAppendMode => Mode == OrderBuilderMode.AppendItems;

    public bool CanSaveDraft => !IsAppendMode;

    // Guests only matter at a table: a takeaway customer just says what they want.
    public bool CanChangeGuests => !IsAppendMode && IsDineIn;

    // Client UAT 2026-12-09 (P1): sending a takeaway used to generate its bill every time, so it showed "Bill requested" instead of
    // "Sent to kitchen". Send to kitchen is the default again; billing with the send is an explicit choice (Bill & send, for a customer
    // who pays up front) for a takeaway or a delivery, and always on the Quick bill counter-sale screen.
    private bool _billOnSendChosen;

    public bool BillOnSend => Mode == OrderBuilderMode.NewOrder && (IsQuickBill || (_billOnSendChosen && IsPackedOrder));

    // The second button beside Send to kitchen: a new takeaway or delivery (the Quick bill screen bills with its one button).
    public bool CanBillAndSend => Mode == OrderBuilderMode.NewOrder && IsPackedOrder && !IsQuickBill;

    // Phase 14 (Phase 9 gap, BD-18): the counter-sale screen. A takeaway order built only from items that need no kitchen; sending it records the
    // order and goes straight to the bill (BillOnSend), so one screen takes the sale from tap to payment.
    public bool IsQuickBill => _context.QuickBill;

    private IEnumerable<MenuEntryDto> Pool(MenuDto menu) => IsQuickBill ? menu.Items.Where(i => !i.RequiresPreparation) : menu.Items;

    public string Title => Mode switch
    {
        _ when IsQuickBill && Mode == OrderBuilderMode.NewOrder => "Quick bill · counter sale",
        OrderBuilderMode.AppendItems => $"{_context.TableCode} · Adding to order #{_context.OrderNumber}",
        OrderBuilderMode.EditDraft => $"{_context.TableCode} · Draft order #{_context.OrderNumber}",
        _ => OrderType switch
        {
            OrderType.Takeaway => string.IsNullOrEmpty(_context.TableCode) ? "Takeaway · New order" : $"{_context.TableCode} · Takeaway",
            OrderType.Delivery => string.IsNullOrEmpty(_context.TableCode) ? "Delivery · New order" : $"{_context.TableCode} · Delivery",
            _ => $"{_context.TableCode} · New order",
        },
    };

    public string GuestText => GuestCount == 1 ? "1 guest" : $"{GuestCount} guests";

    // The box the waiter types the number of guests into; anything that is not 1 to 99 is ignored until it is.
    public string GuestInputText
    {
        get => GuestCount.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var guests) && guests is >= 1 and <= 99)
            {
                if (guests > MaxGuests)
                {
                    ErrorMessage = TooManyGuestsText;
                    guests = MaxGuests;
                    OnPropertyChanged(nameof(GuestInputText));
                }

                GuestCount = guests;
            }
        }
    }

    public int ItemCount => Cart.Sum(c => c.Quantity);

    public decimal ApproxTotal => Cart.Sum(c => c.LineTotal);

    public string SummaryText => ItemCount == 0
        ? "Cart is empty"
        : $"{ItemCount} item{(ItemCount == 1 ? string.Empty : "s")} · total {_currency}{ApproxTotal.ToString("N2", CultureInfo.CurrentCulture)}";

    public string SendText => IsSending ? "Sending…" : IsSupplemental ? OrderWorkspace.SupplementalSendText(ExistingOrder) : IsAppendMode ? "Send added items" : IsQuickBill && Mode == OrderBuilderMode.NewOrder ? "Bill & send to kitchen" : "Send to kitchen";

    public string BillAndSendText => IsSending ? "Sending…" : "Bill & send";

    // ---- Phase 6: items the server would not add (ORD-010, AO3, ORD-008) ------------------------------------------------------------
    private string? _refusalCode;
    private AppendConflictDto? _refusalConflict;
    // One key per supplemental send, kept until the server answers definitely: a retry after a lost answer is replayed.
    private Guid? _supplementalKey;

    // Why the last send of added items was refused, in the words both clients use; null when nothing was refused. The cart is always kept.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppendRefusal), nameof(ShowReviewAndResend), nameof(CanWithdrawBill), nameof(CanSendSupplemental), nameof(IsSupplemental), nameof(SendText), nameof(SupplementalSendText))]
    private string? _appendRefusal;

    // The order the items are added to, as the server last showed it (AO2).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSupplemental), nameof(SendText), nameof(SupplementalSendText), nameof(ExistingBatches), nameof(HasExistingItems), nameof(OrderHeader),
        nameof(SeatingSummaryText), nameof(ExistingSubtotal), nameof(ExistingSubtotalText), nameof(CombinedEstimate), nameof(CombinedEstimateText), nameof(ShowCombinedEstimate))]
    private OrderDetailDto? _existingOrder;

    public bool HasAppendRefusal => AppendRefusal is not null;

    public bool ShowReviewAndResend => AppendRefusal is not null && _refusalCode is ErrorCodes.ConcurrencyConflict or ErrorCodes.OrderLocked;

    // The order's own waiter or the counter (billing.operate) may take a bill request back; the server checks the same, and a claimed bill.
    public bool CanWithdrawBill => AppendRefusal is not null && _refusalCode == ErrorCodes.WithdrawBillFirst && ExistingOrder is { } order
        && _session?.User is { } user && (order.WaiterId == user.Id || user.Permissions.Contains(Permissions.BillingOperate));

    public bool CanSendSupplemental => AppendRefusal is not null && _refusalCode == ErrorCodes.OrderPaid;

    // A paid (or part paid) order takes new items only as a supplemental order, billed on its own ("Bill A+").
    public bool IsSupplemental => IsAppendMode && (OrderWorkspace.TakesSupplementalOrder(ExistingOrder) || _refusalCode == ErrorCodes.OrderPaid);

    public string SupplementalSendText => OrderWorkspace.SupplementalSendText(ExistingOrder);

    // ---- AO2 (Phase 6 Task 6): the ordering workspace in append mode shows what is already ordered apart from the new items -------------
    public IReadOnlyList<ExistingBatch> ExistingBatches => IsAppendMode ? OrderWorkspace.Batches(ExistingOrder) : Array.Empty<ExistingBatch>();

    public bool HasExistingItems => ExistingBatches.Count > 0;

    // Table or group, bill letter and chairs, order number, waiter.
    public string OrderHeader => IsAppendMode ? OrderWorkspace.Header(ExistingOrder) : string.Empty;

    public decimal ExistingSubtotal => OrderWorkspace.ExistingSubtotal(ExistingOrder);

    public decimal NewSubtotal => ApproxTotal;

    public decimal CombinedEstimate => OrderWorkspace.CombinedEstimate(ExistingOrder, NewSubtotal);

    // A supplemental order is billed on its own: adding it to the paid order's total would mislead.
    public bool ShowCombinedEstimate => IsAppendMode && !IsSupplemental;

    public string ExistingSubtotalText => $"Already ordered: {_currency}{ExistingSubtotal.ToString("N2", CultureInfo.CurrentCulture)}";

    public string NewSubtotalText => $"New items: {_currency}{NewSubtotal.ToString("N2", CultureInfo.CurrentCulture)}";

    public string CombinedEstimateText => $"Combined (estimate): {_currency}{CombinedEstimate.ToString("N2", CultureInfo.CurrentCulture)}";

    private void ClearAppendRefusal()
    {
        _refusalCode = null;
        _refusalConflict = null;
        AppendRefusal = null;
    }

    // "Review & resend": the order as it is now was read again when the send was refused; this sends the kept items as a new operation.
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task ReviewAndResendAsync()
    {
        ClearAppendRefusal();
        await SendAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task WithdrawBillAsync()
    {
        if (!CanWithdrawBill || ExistingOrder is not { } order)
        {
            return;
        }

        var reason = await _dialogs.PromptAsync(
            $"Withdraw the bill request of order #{order.OrderNumber}",
            "Why is the bill request withdrawn? The bill is voided and items can be added again.",
            "Withdraw bill request");
        if (string.IsNullOrWhiteSpace(reason))
        {
            return;
        }

        IsSending = true;
        try
        {
            var rowVersion = _refusalConflict?.OrderRowVersion is { Length: > 0 } version ? version : order.RowVersion;
            var result = await _ordersApi.WithdrawBillAsync(order.Id, new WithdrawBillRequest { Reason = reason.Trim(), RowVersion = rowVersion }, Guid.NewGuid());
            if (result.Success && result.Data is { } reopened)
            {
                ExistingOrder = reopened;
                ClearAppendRefusal();
                _lastError = null;
                SaveLocalDraft();
                _notifications.Success($"Bill request for order #{reopened.OrderNumber} withdrawn. Send the added items again.");
            }
            else
            {
                ErrorMessage = ApiFailures.Describe(result);
            }
        }
        finally
        {
            IsSending = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendSupplementalAsync() => SendAsync();

    // A supplemental order (AO3): the paid order is never changed; the new items become an order of their own, billed separately.
    private Task<SendOutcome<OrderDetailDto>> SupplementalAsync()
    {
        _supplementalKey ??= Guid.NewGuid();
        var key = _supplementalKey.Value;
        var request = new AppendOrderItemsRequest { Items = Cart.Select(c => c.ToInput()).ToList() };
        return _submitter.SendAsync(ct => _ordersApi.CreateSupplementalAsync(_context.OrderId!.Value, request, key, ct));
    }

    public bool IsCartEmpty => Cart.Count == 0;

    public async Task OnNavigatedToAsync(object? parameter)
    {
        if (parameter is OrderBuilderContext context)
        {
            _context = context;
            OrderType = context.OrderType;
            _localId = context.DraftId ?? Guid.NewGuid();
        }

        GuestCount = Math.Max(1, _context.GuestCount);
        OnPropertyChanged(string.Empty);

        // Owner trial 2026-12-06: a menu imported while this terminal was running stayed invisible here until the app was restarted
        // (the cached menu was never re-checked once it existed). Every open now asks the server for a newer version: with no
        // change that is one small NotModified answer. The cached menu shows at once; a newer one rebuilds the tiles via Changed.
        _menuCache.Changed -= OnMenuChanged;
        _menuCache.Changed += OnMenuChanged;
        if (_menuCache.Menu is null)
        {
            await _menuCache.RefreshAsync();
        }
        else
        {
            _ = _menuCache.RefreshAsync();
        }

        var settings = await _systemApi.GetPublicSettingsAsync();
        _currency = settings.Data?.FirstOrDefault(s => s.Key == SettingKeys.CurrencySymbol)?.Value ?? string.Empty;

        await LoadFrequentAsync();
        BuildMenu();
        await LoadSeatsAsync();
        await RestoreAsync();
        await AutoCheckPendingKeyAsync();
    }

    // Phase 17 (RC2, Desktop twin of the Android check): a draft restored with an unconfirmed send asks the server once what became of its key.
    // A FOUND order finishes the send (cart and draft cleared, nothing is sent again). Not found or offline changes nothing: the first request
    // may still be committing, so the key is never auto-cleared (the "Check status" button and the verbatim replay remain).
    private async Task AutoCheckPendingKeyAsync()
    {
        if (_pendingKey is not { } key)
        {
            return;
        }

        var known = await _ordersApi.GetByKeyAsync(key);
        if (!known.Success || known.Data is not { } order)
        {
            return;
        }

        _pendingKey = null;
        _pendingRequest = null;
        _pendingKind = PendingSendKind.Send;
        _lastError = null;
        _drafts.TryDelete(CurrentDraftKey, key);
        Cart.Clear();
        _notifications.Success(order.Status == OrderStatus.Draft
            ? $"Order #{order.OrderNumber} was saved as a held order. Nothing is left to send."
            : $"Order #{order.OrderNumber} had already reached the kitchen. Nothing is left to send.");
        if (_context.TableId.HasValue && OrderType == OrderType.DineIn)
        {
            await _navigation.NavigateToAsync(ModuleRegistry.Tables, _context.TableId.Value);
        }
        else
        {
            await _navigation.NavigateToAsync(ModuleRegistry.Orders);
        }
    }

    // The seats come from the floor map: this table's own plus those of the tables merged into it.
    private async Task LoadSeatsAsync()
    {
        SeatChoices.Clear();
        SeatChoices.Add(WholeTable);
        _allSeatCodes = new List<string>();
        SeatPicks.Clear();
        SelectedSeat = WholeTable;
        ForTableChoices.Clear();
        ForTableChoices.Add(NoTable);
        ForTable = NoTable;
        _serverSeatGroups = Array.Empty<string>();
        _serverChairIds = Array.Empty<int>();
        _summaryBillLetter = null;
        var map = _floorApi is null ? null : await _floorApi.GetMapAsync();
        await LoadServerSeatGroupsAsync();
        _seatTableCount = 1;
        if (map is { Success: true, Data: not null })
        {
            var tables = map.Data.Sections.SelectMany(s => s.Tables).ToList();
            _tableStamp = tables.FirstOrDefault(t => t.Id == _context.TableId)?.OccupancyStamp;

            // Client UAT 2026-12-09 (merged tables): the seats listed the joined tables but the chairs came from the primary table only, so a party of ten on
            // T01 (4) + T02 (6) could never be given T02's chairs here. Both come from the same group membership now: the table and the
            // tables joined to it (authoritative MergedIntoTableId, kept in step with the table group by the server).
            var primary = tables.FirstOrDefault(t => t.Id == _context.TableId);
            var companions = primary is null
                ? new List<TableDto>()
                : tables.Where(t => t.MergedIntoTableId == primary.Id).OrderBy(t => t.Code, StringComparer.OrdinalIgnoreCase).ToList();
            _seatTableCount = 1 + companions.Count;
            _groupTableCodes = primary is null ? Array.Empty<string>() : companions.Prepend(primary).Select(t => t.Code).ToList();
            LoadChairs(primary, companions);
            if (primary is not null && OrderType == OrderType.DineIn)
            {
                foreach (var table in companions.Prepend(primary))
                {
                    foreach (var seat in table.SeatCodes)
                    {
                        SeatChoices.Add(seat);
                        _allSeatCodes.Add(seat);
                    }
                }
            }

            foreach (var table in tables.Where(t => t.Status is not (TableStatus.Available or TableStatus.OutOfService)).OrderBy(t => t.Code, StringComparer.OrdinalIgnoreCase))
            {
                ForTableChoices.Add(table.Code);
            }
        }

        RebuildSeatPicks();
        OnPropertyChanged(nameof(HasSeats));
        OnPropertyChanged(nameof(IsWholeTable));
        OnPropertyChanged(nameof(HasForTableChoices));
        // The panel starts open only while this party still has no chairs; once seated the summary line is enough.
        IsChairPanelOpen = ShowChairPicker && !ChairPicks.Any(c => c.IsSelected);
        RaiseChairSummary();
    }

    // The chairs of the table and of every table joined to it, each a physical chair with its own id. A new order may take the free ones;
    // a held order being edited also has its own chairs (ticked) and may give them back.
    private void LoadChairs(TableDto? table, IReadOnlyList<TableDto> companions)
    {
        foreach (var old in ChairPicks)
        {
            old.PropertyChanged -= OnChairPickChanged;
        }

        ChairPicks.Clear();
        _chairsCustomized = false;
        var editing = Mode == OrderBuilderMode.EditDraft && _context.OrderId is not null;
        if (table is not null && OrderType == OrderType.DineIn && (_context.OrderId is null || editing))
        {
            var own = editing ? _context.OrderId : null;
            var serverOwn = _serverChairIds.ToHashSet();
            foreach (var member in companions.Prepend(table))
            {
                foreach (var chair in member.Chairs.OrderBy(c => c.Number))
                {
                    // The order's own chairs come from the order itself (a waiter's floor map may mask another's group).
                    var dto = editing && serverOwn.Contains(chair.Id) ? chair with { ActiveOrderId = own } : chair;
                    var pick = new ChairPickViewModel(dto, member.Code, own, qualify: companions.Count > 0);
                    pick.PropertyChanged += OnChairPickChanged;
                    ChairPicks.Add(pick);
                }
            }
        }

        AutoSelectChairs();
        OnPropertyChanged(nameof(ShowChairPicker));
        OnPropertyChanged(nameof(ChairPickerHint));
    }

    private void OnChairPickChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChairPickViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(SeatingSummaryText));
        }

        if (e.PropertyName == nameof(ChairPickViewModel.IsSelected) && !_settingChairs)
        {
            _chairsCustomized = true;
            // UAT-01 (parity with Android): the chairs tapped are the party, so the guest count follows them.
            var picked = ChairPicks.Count(c => c.IsSelected);
            if (picked > 0 && picked != GuestCount)
            {
                GuestCount = picked;
                OnPropertyChanged(nameof(GuestInputText));
                OnPropertyChanged(nameof(GuestText));
            }
        }
    }

    // Until the waiter taps a chair, the party gets the lowest free chairs, one per guest.
    private void AutoSelectChairs()
    {
        if (_chairsCustomized || ChairPicks.Count == 0)
        {
            return;
        }

        // The order's own chairs first, then free chairs table by table (the primary table, then the joined ones) - by chair id, never by
        // number, since T01-C1 and T02-C1 are two different chairs.
        var chosen = ChairPicks.Select((c, i) => (Chair: c, Index: i)).Where(x => x.Chair.IsSelectable)
            .OrderBy(x => x.Chair.IsOwn ? 0 : 1).ThenBy(x => x.Index)
            .Take(Math.Max(1, GuestCount)).Select(x => x.Chair.Id).ToHashSet();
        _settingChairs = true;
        try
        {
            foreach (var pick in ChairPicks)
            {
                pick.IsSelected = chosen.Contains(pick.Id);
            }
        }
        finally
        {
            _settingChairs = false;
        }
    }

    // The seat groups the order already has on the server (another terminal may have added some since this screen opened).
    private async Task LoadServerSeatGroupsAsync()
    {
        if (_context.OrderId is not { } existingOrderId || (OrderType != OrderType.DineIn && !IsAppendMode))
        {
            return;
        }

        var existing = await _ordersApi.GetAsync(existingOrderId);
        if (existing.Success && existing.Data is not null)
        {
            // The summary line names the order's bill (a held order being edited too, not only one being added to).
            _summaryBillLetter = existing.Data.BillLetter;
            if (IsAppendMode)
            {
                // Also what the "Already ordered" side shows and what a withdraw or a supplemental order needs (AO2, AO3).
                ExistingOrder = existing.Data;

                // UAT-03/05: a delivery being continued shows the customer the order already has; nothing is asked again.
                if (existing.Data.OrderType == OrderType.Delivery)
                {
                    CustomerName = existing.Data.CustomerName ?? string.Empty;
                    CustomerPhone = existing.Data.CustomerPhone ?? string.Empty;
                    DeliveryAddress = existing.Data.DeliveryAddress ?? string.Empty;
                    DeliveryNotes = existing.Data.DeliveryNotes ?? string.Empty;
                    OnPropertyChanged(nameof(DeliverySummaryText));
                    OnPropertyChanged(nameof(AppendCustomerText));
                    OnPropertyChanged(nameof(ShowAppendCustomer));
                }
            }

            if (OrderType == OrderType.DineIn)
            {
                _serverSeatGroups = existing.Data.SeatGroups.Select(g => g.SeatCode).ToList();
                _serverChairIds = existing.Data.Chairs.Where(c => c.IsActive).Select(c => c.ChairId).ToList();
            }
        }
    }

    public void OnNavigatedFrom() => _menuCache.Changed -= OnMenuChanged;

    // Phase 17 (RT-007): after a reconnect (or a missed-event resync) the menu/stock, the free chairs and the table's
    // lock state are read again. The cart, the notes and the waiter's seat and chair choices are kept.
    public async Task RefreshAsync()
    {
        try
        {
            await _menuCache.RefreshAsync();
            var chairs = ChairPicks.Where(c => c.IsSelected).Select(c => c.Id).ToHashSet();
            var customized = _chairsCustomized;
            var seat = SelectedSeat;
            var forTable = ForTable;

            await LoadSeatsAsync();

            if (seat is not null && SeatChoices.Contains(seat))
            {
                SelectedSeat = seat;
            }

            if (forTable is not null && ForTableChoices.Contains(forTable))
            {
                ForTable = forTable;
            }

            if (customized)
            {
                _settingChairs = true;
                try
                {
                    foreach (var pick in ChairPicks)
                    {
                        pick.IsSelected = chairs.Contains(pick.Id) && pick.IsSelectable;
                    }
                }
                finally
                {
                    _settingChairs = false;
                }

                _chairsCustomized = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failed reload leaves the screen as it was; Send re-validates everything on the server anyway.
        }
    }

    partial void OnSelectedCategoryChanged(MenuCategoryDto? value) => ShowItems();

    partial void OnSearchTextChanged(string value) => ShowItems();

    // The customer of a takeaway or delivery is part of the draft (RT-010).
    partial void OnCustomerNameChanged(string value) => SaveLocalDraft();

    partial void OnCustomerPhoneChanged(string value) => SaveLocalDraft();

    partial void OnDeliveryAddressChanged(string value) => SaveLocalDraft();

    partial void OnDeliveryNotesChanged(string value) => SaveLocalDraft();

    partial void OnGuestCountChanged(int value)
    {
        RebuildSeatPicks();
        AutoSelectChairs();
        SaveLocalDraft();
        RaiseChairSummary();
    }

    partial void OnIsSendingChanged(bool value)
    {
        OnPropertyChanged(nameof(SendText));
        OnPropertyChanged(nameof(BillAndSendText));
    }

    [RelayCommand]
    private void AddItem(MenuTileViewModel? tile)
    {
        if (tile is null || tile.IsSoldOut)
        {
            return;
        }

        ErrorMessage = null;
        if ((tile.HasModifiers || tile.HasPortions) && _menuCache.Menu is { } menu)
        {
            var groups = tile.Item.ModifierGroupIds
                .Select(id => menu.ModifierGroups.FirstOrDefault(g => g.Id == id))
                .Where(g => g is not null)
                .Cast<MenuModifierGroupDto>();
            Picker = new ModifierPickerViewModel(tile.Item, groups) { CurrencySymbol = _currency };
            return;
        }

        // One price: the item's only portion (an older server sends none, then the item's price is used).
        var portion = tile.Item.Portions.FirstOrDefault(p => p.IsDefault) ?? tile.Item.Portions.FirstOrDefault();
        AddLine(new DraftLine
        {
            MenuItemId = tile.Item.Id,
            Name = tile.Item.Name,
            UnitPrice = portion?.Price ?? tile.Item.Price,
            PortionId = portion?.Id,
            PackagingCharge = tile.Item.PackagingCharge,
            IsParcel = IsParcelMode || IsPackedOrder,
            SeatCode = SeatForNewLine,
        });
    }

    [RelayCommand]
    private void ToggleParcel(CartItemViewModel? line)
    {
        if (line is not null && !IsPackedOrder)
        {
            line.IsParcel = !line.IsParcel;
            OnCartChanged();
        }
    }

    [RelayCommand]
    private void ToggleOption(PickerOptionViewModel? option)
    {
        if (option is not null && Picker?.GroupOf(option) is { } group)
        {
            group.Toggle(option);
            Picker.ErrorMessage = null;
            Picker.RefreshTotal();
        }
    }

    // UAT-02: Edit item reopens the full picker for an unsent line, with its portion, extras, quantity, note and parcel flag chosen. The
    // separate note button stays for a quick kitchen note. Lines already sent are changed through the order's amendment actions, not here.
    [RelayCommand]
    private void EditItem(CartItemViewModel? line)
    {
        if (line is null || !Cart.Contains(line))
        {
            return;
        }

        ErrorMessage = null;
        var item = _menuCache.Menu?.Items.FirstOrDefault(i => i.Id == line.MenuItemId);
        if (item is null)
        {
            ErrorMessage = $"{line.Name} is no longer on the menu. Remove the line, or send it as it is if the kitchen still has it.";
            return;
        }

        if (!item.IsAvailable)
        {
            ErrorMessage = $"{item.Name} is sold out now, so it cannot be changed. Remove the line, or keep it as it is.";
            return;
        }

        var groups = item.ModifierGroupIds
            .Select(id => _menuCache.Menu!.ModifierGroups.FirstOrDefault(g => g.Id == id))
            .Where(g => g is not null)
            .Cast<MenuModifierGroupDto>();
        var picker = new ModifierPickerViewModel(item, groups) { ShowParcelChoice = !IsPackedOrder, CurrencySymbol = _currency };
        picker.BeginEdit(line);
        Picker = picker;
    }

    [RelayCommand]
    private void SelectPortion(PickerPortionViewModel? portion) => Picker?.Select(portion);

    [RelayCommand]
    private void PickerQuantity(string? delta)
    {
        if (Picker is not null && int.TryParse(delta, out var step))
        {
            Picker.Quantity = Math.Clamp(Picker.Quantity + step, 1, OrderLimits.MaxQuantity);
        }
    }

    [RelayCommand]
    private void ConfirmPicker()
    {
        if (Picker is not { } picker || picker.TryBuild() is not { } line)
        {
            return;
        }

        var menuItem = _menuCache.Menu?.Items.FirstOrDefault(i => i.Id == line.MenuItemId);
        var packaging = menuItem?.PackagingCharge ?? 0m;
        if (picker.EditingLine is { } target)
        {
            if (!Cart.Contains(target))
            {
                Picker = null;
                return;
            }

            // A counted dish: the cart may not ask for more than is left (other lines of the same dish count too). The server checks again on send.
            if (menuItem?.StockRemaining is { } left)
            {
                var wanted = Cart.Where(c => !ReferenceEquals(c, target) && c.MenuItemId == line.MenuItemId).Sum(c => c.Quantity) + line.Quantity;
                if (wanted > left)
                {
                    picker.ErrorMessage = $"Only {left.ToString("0.###", CultureInfo.CurrentCulture)} {menuItem.Name} left.";
                    return;
                }
            }

            target.ApplyCustomization(line with { PackagingCharge = packaging, IsParcel = IsPackedOrder || line.IsParcel, SeatCode = target.SeatCode });
            Picker = null;
            return;
        }

        AddLine(line with { Notes = null, PackagingCharge = packaging, IsParcel = IsParcelMode || IsPackedOrder, SeatCode = SeatForNewLine });
        Picker = null;
    }

    [RelayCommand]
    private void CancelPicker() => Picker = null;

    [RelayCommand]
    private void Increase(CartItemViewModel? line)
    {
        if (line is { CanIncrease: true })
        {
            line.Quantity++;
        }
    }

    [RelayCommand]
    private void Decrease(CartItemViewModel? line)
    {
        if (line is null)
        {
            return;
        }

        if (line.Quantity > 1)
        {
            line.Quantity--;
        }
        else
        {
            Cart.Remove(line);
        }
    }

    [RelayCommand]
    private void Remove(CartItemViewModel? line)
    {
        if (line is not null)
        {
            Cart.Remove(line);
        }
    }

    [RelayCommand]
    private void EditNote(CartItemViewModel? line)
    {
        NoteTarget = line;
        NoteText = line?.Notes ?? string.Empty;
    }

    [RelayCommand]
    private void AddQuickNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note) || NoteText.Contains(note, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        NoteText = string.IsNullOrWhiteSpace(NoteText) ? note : $"{NoteText.TrimEnd()}, {note}";
    }

    [RelayCommand]
    private void ApplyNote()
    {
        if (NoteTarget is not null)
        {
            var text = NoteText.Trim();
            NoteTarget.Notes = text.Length == 0 ? null : text[..Math.Min(text.Length, OrderLimits.NotesMaxLength)];
        }

        NoteTarget = null;
    }

    [RelayCommand]
    private void CancelNote() => NoteTarget = null;

    [RelayCommand]
    private void IncreaseGuests()
    {
        if (GuestCount >= MaxGuests)
        {
            ErrorMessage = TooManyGuestsText;
            return;
        }

        GuestCount = GuestCount + 1;
    }

    [RelayCommand]
    private void DecreaseGuests() => GuestCount = Math.Max(GuestCount - 1, 1);

    [RelayCommand]
    private Task BackAsync() => BackAsyncCore();

    // The Back button names where it goes: the table screen, or the orders list for a takeaway or delivery being continued.
    public string BackText => !_context.TableId.HasValue && _context.OrderId is not null && OrderType != OrderType.DineIn
        ? (CanOpenOrdersScreen ? "Orders" : "My orders")
        : "Tables";

    private Task BackAsyncCore() => _context.TableId.HasValue
        ? _navigation.NavigateToAsync(ModuleRegistry.Tables, _context.TableId.Value)
        : _context.OrderId is { } orderId && OrderType != OrderType.DineIn
            ? GoToTablelessHomeAsync(orderId)
            : _navigation.NavigateToAsync(ModuleRegistry.Tables);

    private bool CanSend() => !IsSending;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SaveDraftAsync()
    {
        if (IsAppendMode)
        {
            return;
        }

        await RunAsync(submit: false);
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        _billOnSendChosen = false;
        if (Cart.Count == 0)
        {
            ErrorMessage = "Add at least one item.";
            return;
        }

        await RunAsync(submit: true);
    }

    // Bill & send: the takeaway or delivery goes to the kitchen and its bill is generated straight away (advance payment at the counter).
    // The choice lasts for this send and its automatic retry only.
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task BillAndSendAsync()
    {
        if (!CanBillAndSend)
        {
            return;
        }

        if (Cart.Count == 0)
        {
            ErrorMessage = "Add at least one item.";
            return;
        }

        _billOnSendChosen = true;
        try
        {
            await RunAsync(submit: true);
        }
        finally
        {
            _billOnSendChosen = false;
        }
    }

    // A line whose portion is no longer on the menu is never sent with a guessed portion: it has to be removed and added again.
    private string? UnresolvedPortionMessage()
    {
        var names = Cart.Where(c => c.NeedsPortionChoice).Select(c => c.DisplayName).Distinct().ToList();
        return names.Count == 0
            ? null
            : $"The portion of {string.Join(", ", names)} is no longer on the menu. Remove the line and add it again to choose a portion.";
    }

    // After a draft or a saved order was loaded: ties each line to a portion of today's menu (by id, then by name). An item with a
    // single portion needs no choice; a line whose portion is gone, or that never had one on an item with several, is flagged.
    private void ResolvePortions()
    {
        if (_menuCache.Menu is not { } menu)
        {
            return;
        }

        foreach (var line in Cart)
        {
            var item = menu.Items.FirstOrDefault(i => i.Id == line.MenuItemId);
            if (item is null || item.Portions.Count == 0)
            {
                continue;
            }

            var found = (line.PortionId is { } id ? item.Portions.FirstOrDefault(p => p.Id == id) : null)
                ?? (string.IsNullOrWhiteSpace(line.PortionName)
                    ? null
                    : item.Portions.FirstOrDefault(p => string.Equals(p.Name, line.PortionName, StringComparison.OrdinalIgnoreCase)));
            if (found is not null)
            {
                line.ResolvePortion(found.Id);
            }
            else if (line.PortionId is null && string.IsNullOrWhiteSpace(line.PortionName) && item.Portions.Count == 1)
            {
                line.ResolvePortion(item.Portions[0].Id);
            }
            else
            {
                line.NeedsPortionChoice = true;
            }
        }
    }

    private async Task RunAsync(bool submit)
    {
        if (UnresolvedPortionMessage() is { } portionMessage)
        {
            ErrorMessage = portionMessage;
            return;
        }

        IsSending = true;
        ErrorMessage = null;
        ConnectionBanner = null;
        try
        {
            // An earlier send whose answer was lost is settled first: replayed as it was, or looked up - never guessed (RT-001/002).
            var outcome = (Mode == OrderBuilderMode.EditDraft ? null : await SettlePendingAsync(submit ? PendingSendKind.Send : PendingSendKind.Hold))
                ?? await (Mode switch
                {
                    OrderBuilderMode.AppendItems => IsSupplemental ? SupplementalAsync() : AppendAsync(),
                    OrderBuilderMode.EditDraft => SaveServerDraftAsync(submit, _context.OrderId!.Value, _orderRowVersion),
                    _ => CreateAsync(submit),
                });
            await HandleOutcomeAsync(outcome, submit);
        }
        finally
        {
            IsSending = false;
        }
    }

    private Task<SendOutcome<OrderDetailDto>> CreateAsync(bool submit)
    {
        if (OrderType == OrderType.Delivery && submit && !IsDeliveryComplete)
        {
            ErrorMessage = "Customer name, phone and delivery address are required for delivery.";
            IsDeliveryDetailsOpen = true;
            return Task.FromResult(new SendOutcome<OrderDetailDto>(SendStatus.Rejected,
                ApiResult<OrderDetailDto>.Fail(ErrorCodes.ValidationError, ErrorMessage)));
        }

        var built = new CreateOrderRequest
        {
            OrderType = OrderType,
            TableId = OrderType == OrderType.DineIn ? _context.TableId : null,
            CustomerName = OrderType == OrderType.Delivery ? CustomerName : null,
            CustomerPhone = OrderType == OrderType.Delivery ? CustomerPhone : null,
            DeliveryAddress = OrderType == OrderType.Delivery ? DeliveryAddress : null,
            DeliveryNotes = OrderType == OrderType.Delivery ? DeliveryNotes : null,
            Notes = OrderType == OrderType.Takeaway && ForTable is { Length: > 0 } forTable && forTable != NoTable ? $"Parcel for table {forTable}" : null,
            GuestCount = GuestCount,
            // Physical chair ids: bare numbers would mean the primary table only, so T02-C1 would have been taken as T01-C1.
            ChairIds = ShowChairPicker ? ChairPicks.Where(c => c.IsSelected).Select(c => c.Id).ToList() : Array.Empty<int>(),
            Items = Cart.Select(c => c.ToInput()).ToList(),
            Submit = submit,
        };
        var key = EnsurePendingRequest(submit ? PendingSendKind.Send : PendingSendKind.Hold, isAppend: false, built);
        var request = JsonSerializer.Deserialize<CreateOrderRequest>(_pendingRequest!, PosJson.Options)!;
        return _submitter.SendAsync(ct => _ordersApi.CreateAsync(request, key, ct));
    }

    private Task<SendOutcome<OrderDetailDto>> AppendAsync()
    {
        var key = EnsurePendingRequest(PendingSendKind.Send, isAppend: true, new AppendOrderItemsRequest { Items = Cart.Select(c => c.ToInput()).ToList() });
        var request = JsonSerializer.Deserialize<AppendOrderItemsRequest>(_pendingRequest!, PosJson.Options)!;
        return _submitter.SendAsync(ct => _ordersApi.AppendItemsAsync(_context.OrderId!.Value, request, key, ct));
    }

    // Client UAT 2026-12-09 (merged tables): a held order whose guests or chairs changed here saves that first, as real chairs (and the guest count with
    // them) in one server step, then its dishes. Before, the guest box only changed a number on this screen.
    private async Task<SendOutcome<OrderDetailDto>?> SaveDraftChairsAsync(int orderId, string rowVersion)
    {
        if (Mode != OrderBuilderMode.EditDraft || !ShowChairPicker)
        {
            return null;
        }

        var picked = ChairPicks.Where(c => c.IsSelected).Select(c => c.Id).ToHashSet();
        var add = picked.Except(_serverChairIds).ToList();
        var remove = _serverChairIds.Except(picked).ToList();
        if (picked.Count == 0 || (add.Count == 0 && remove.Count == 0))
        {
            return null;
        }

        var changed = await _submitter.SendAsync(ct => _ordersApi.ChangeChairsAsync(orderId, new ChangeOrderChairsRequest
        {
            AddChairIds = add,
            RemoveChairIds = remove,
            Reason = ChairReleaseReason.Moved,
            GuestCount = Math.Max(GuestCount, picked.Count),
            RowVersion = rowVersion,
        }, ct));
        if (changed.Status == SendStatus.Succeeded && changed.Data is { } order)
        {
            _serverChairIds = order.Chairs.Where(c => c.IsActive).Select(c => c.ChairId).ToList();
        }

        return changed;
    }

    private async Task<SendOutcome<OrderDetailDto>> SaveServerDraftAsync(bool submit, int orderId, string rowVersion)
    {
        if (await SaveDraftChairsAsync(orderId, rowVersion) is { } chairs)
        {
            if (chairs.Status != SendStatus.Succeeded)
            {
                return chairs;
            }

            rowVersion = chairs.Data!.RowVersion;
            _orderRowVersion = rowVersion;
        }

        var replaced = await _submitter.SendAsync(ct => _ordersApi.ReplaceItemsAsync(orderId, new ReplaceOrderItemsRequest
        {
            Items = Cart.Select(c => c.ToInput()).ToList(),
            RowVersion = rowVersion,
        }, ct));
        if (replaced.Status != SendStatus.Succeeded || !submit)
        {
            return replaced;
        }

        _orderRowVersion = replaced.Data!.RowVersion;
        // One key for this Submit and its automatic retries: a retry after a lost answer is replayed, never run twice (ORD-009).
        var submitKey = Guid.NewGuid();
        var submitted = await _submitter.SendAsync(ct => _ordersApi.SubmitAsync(orderId, submitKey, ct));

        // A retry after a lost response finds the order already sent: that is the success we were waiting for.
        return submitted.Status == SendStatus.Rejected && submitted.Data is { Status: not OrderStatus.Draft }
            ? submitted with { Status = SendStatus.Succeeded, LastResult = ApiResult<OrderDetailDto>.Ok(submitted.Data) }
            : submitted;
    }

    private async Task HandleOutcomeAsync(SendOutcome<OrderDetailDto> outcome, bool submit)
    {
        switch (outcome.Status)
        {
            case SendStatus.Succeeded:
                var resolvedKey = _pendingKey;
                _pendingKey = null;
                _pendingRequest = null;
                _pendingKind = PendingSendKind.Send;
                _lastError = null;
                if (submit)
                {
                    RecordOrdered();
                }

                _supplementalKey = null;
                ClearAppendRefusal();
                _drafts.TryDelete(CurrentDraftKey, resolvedKey);
                var order = outcome.Data!;
                _notifications.Success(submit
                    ? order.Status == OrderStatus.Served && !IsAppendMode ? $"Order #{order.OrderNumber} recorded - nothing needs the kitchen, so it is ready to bill."
                    : order.ParentOrderId is not null ? $"Order #{order.OrderNumber} ({OrderWorkspace.SupplementalLabel(ExistingOrder)}) sent to the kitchen."
                    : IsAppendMode ? $"Added items sent for order #{order.OrderNumber}." : $"Order #{order.OrderNumber} sent to the kitchen."
                    : $"Draft saved as order #{order.OrderNumber}.");
                if (submit && BillOnSend)
                {
                    await BillTakeawayAsync(order);
                    return;
                }

                if (_context.TableId.HasValue && OrderType == OrderType.DineIn)
                {
                    await _navigation.NavigateToAsync(ModuleRegistry.Tables, _context.TableId.Value);
                }
                else
                {
                    // UAT-05: back to the same takeaway or delivery (its new KOT shows there), on a screen this user may open.
                    await GoToTablelessHomeAsync(order.Id);
                }
                return;

            case SendStatus.Rejected:
                var spentKey = _pendingKey;
                _pendingKey = null;
                _pendingRequest = null;
                _pendingKind = PendingSendKind.Send;
                _supplementalKey = null;
                if (IsAppendMode && OrderWorkspace.IsAppendRefusal(outcome.LastResult.ErrorCode))
                {
                    // The server would not add the items (ORD-010, AO3): nothing was added and the key is spent. The cart stays; the banner says
                    // why and offers the way on (Review & resend, Withdraw bill request, a supplemental order, or a manager's reopen).
                    var code = outcome.LastResult.ErrorCode!;
                    var conflict = outcome.LastResult.ErrorDataAs<AppendConflictDto>();
                    await LoadServerSeatGroupsAsync();
                    RefreshSeatOwners();
                    _refusalCode = code;
                    _refusalConflict = conflict;
                    AppendRefusal = OrderWorkspace.DescribeAppendRefusal(code, conflict, ExistingOrder, outcome.LastResult.Message);
                    _lastError = AppendRefusal;
                    SaveLocalDraft(spentKey);
                    return;
                }

                ErrorMessage = DescribeRejection(outcome.LastResult);
                _lastError = ErrorMessage;
                SaveLocalDraft(spentKey);
                if (outcome.LastResult.HasError(ErrorCodes.ChairConflict) || outcome.LastResult.HasError(ErrorCodes.NotEnoughChairs))
                {
                    // Somebody took a chair first: show what is really free now and keep the cart.
                    await LoadSeatsAsync();
                }

                if (_context.OrderId is not null)
                {
                    // Another terminal may have taken some of these seats: show what is really taken now, so the next tap is right.
                    await LoadServerSeatGroupsAsync();
                    RefreshSeatOwners();
                }

                return;

            default:
                SaveLocalDraft();
                ConnectionBanner = "Connection unavailable — the order was NOT confirmed. Your items are kept on this terminal.";
                if (await _dialogs.ConfirmAsync(
                        "Order not confirmed",
                        "The server did not answer. Check the Wi-Fi/LAN connection, then retry. Retrying can never create a second order.",
                        "Retry",
                        "Keep draft"))
                {
                    await RunAsync(submit);
                }

                return;
        }
    }

    // The order is with the kitchen; now its bill. A cashier (or manager or admin) goes straight to taking payment, a
    // waiter's bill waits in the counter queue.
    private async Task BillTakeawayAsync(OrderDetailDto order)
    {
        var bill = await _ordersApi.RequestBillAsync(order.Id, Guid.NewGuid());
        if (!bill.Success || bill.Data is null)
        {
            _notifications.Error($"Order #{order.OrderNumber} is with the kitchen, but its bill could not be generated: {ApiFailures.Describe(bill)} Request it from Orders.", bill.CorrelationId);
            await _navigation.NavigateToAsync(ModuleRegistry.Orders);
            return;
        }

        // The cashier workspace (Billing) opens the bill, claims it and has the payment column ready.
        if (_session?.User?.Permissions.Contains(Permissions.BillingOperate) == true)
        {
            await _navigation.NavigateToAsync(ModuleRegistry.Billing, bill.Data.Id);
            return;
        }

        _notifications.Success($"Bill {bill.Data.BillNumber} for order #{order.OrderNumber} is waiting at the counter.");
        await _navigation.NavigateToAsync(ModuleRegistry.Orders);
    }

    private static string DescribeRejection(ApiResult<OrderDetailDto> result)
    {
        if (result.HasError(ErrorCodes.TableNotAvailable))
        {
            return $"{result.Message} Go back and open the table's current order.";
        }

        if (result.HasError(ErrorCodes.ChairConflict) || result.HasError(ErrorCodes.NotEnoughChairs))
        {
            return result.Message;
        }

        if (result.HasError(ErrorCodes.IdempotencyKeyReused))
        {
            return "This order may already have been sent from an earlier attempt. Go back and check the table before sending again.";
        }

        if (result.HasError(ErrorCodes.ConcurrencyConflict))
        {
            return "The order was changed on another terminal. Go back and open it again.";
        }

        return ApiFailures.Describe(result);
    }

    // One key per logical operation, and the exact request is stored with it before it leaves the terminal: a retry after a lost reply, a reopened
    // builder or a restart sends the identical request (RT-001). A Hold and a Send never share a key (RT-002).
    private Guid EnsurePendingRequest<TRequest>(PendingSendKind kind, bool isAppend, TRequest request)
    {
        if (_pendingRequest is null)
        {
            _pendingKey = Guid.NewGuid();
            _pendingKind = kind;
            _pendingIsAppend = isAppend;
            _pendingRequest = JsonSerializer.Serialize(request, PosJson.Options);
        }

        SaveLocalDraft();
        return _pendingKey!.Value;
    }

    // Before anything is sent: is an earlier send still waiting for its answer? The same operation on the same items is replayed (same key, same
    // body). Otherwise (a hold then a send, items changed since, or a key without its request) the server is asked what became of the key. Null
    // means "nothing in the way, go on".
    private async Task<SendOutcome<OrderDetailDto>?> SettlePendingAsync(PendingSendKind kind)
    {
        if (_pendingKey is not { } key)
        {
            return null;
        }

        if (_pendingRequest is not null && _pendingKind == kind
            && JsonSerializer.Serialize(JsonSerializer.Deserialize<AppendOrderItemsRequest>(_pendingRequest, PosJson.Options)!.Items, PosJson.Options)
                == JsonSerializer.Serialize(Cart.Select(c => c.ToInput()).ToList(), PosJson.Options))
        {
            return null;
        }

        var known = await _ordersApi.GetByKeyAsync(key);
        if (known.Success && known.Data is { } order)
        {
            if (_pendingKind == PendingSendKind.Hold && kind == PendingSendKind.Send && order.Status == OrderStatus.Draft)
            {
                // The hold reached the server: that held order is the one to send, once.
                return await SaveServerDraftAsync(submit: true, order.Id, order.RowVersion);
            }

            // It reached the server: nothing is sent again. (Changes made after it are not part of that order.)
            return new SendOutcome<OrderDetailDto>(SendStatus.Succeeded, known);
        }

        if (known.IsConnectionFailure)
        {
            return new SendOutcome<OrderDetailDto>(SendStatus.Unconfirmed, known);
        }

        // The server never saw it: this send is a new operation with a key of its own.
        _pendingKey = null;
        _pendingRequest = null;
        _pendingKind = PendingSendKind.Send;
        SaveLocalDraft(key);
        return null;
    }

    private void AddLine(DraftLine line)
    {
        var existing = Cart.FirstOrDefault(c => c.IsSameChoice(line.MenuItemId, line.ModifierOptionIds.ToList(), line.IsParcel, line.SeatCode, line.PortionId));
        if (existing is not null)
        {
            existing.Quantity = Math.Min(existing.Quantity + line.Quantity, OrderLimits.MaxQuantity);
            return;
        }

        Cart.Add(new CartItemViewModel(line));
    }

    private async Task RestoreAsync()
    {
        _restoring = true;
        try
        {
            DraftNeedsReview = false;
            Cart.Clear();
            var local = _drafts.Load(CurrentDraftKey);
            _draftStamp = null;
            if (local is not null && local.Mode == _context.Mode && local.OrderId == _context.OrderId && IsFromAPreviousParty(local))
            {
                // The table has had another party since this was written (DRF-005): ask before it goes into this party's builder.
                var keep = await _dialogs.ConfirmAsync(
                    "Old draft",
                    $"This draft was for a previous party at {_context.TableCode}. Start a new order with these items, or discard the draft?",
                    "Start new with these items",
                    "Discard");
                if (keep)
                {
                    local = local with { OccupancyStamp = _tableStamp };
                }
                else
                {
                    _drafts.Delete(CurrentDraftKey);
                    local = null;
                }
            }

            if (local is not null && local.Mode == _context.Mode && local.OrderId == _context.OrderId)
            {
                _draftStamp = local.OccupancyStamp;
                GuestCount = Math.Max(1, local.GuestCount);
                _pendingKey = local.PendingKey;
                _pendingRequest = local.PendingRequest;
                _pendingIsAppend = local.PendingIsAppend;
                _pendingKind = local.PendingKind;
                _lastError = local.LastError;
                DraftNeedsReview = local.NeedsReview;
                if (OrderType != OrderType.DineIn)
                {
                    CustomerName = local.CustomerName ?? string.Empty;
                    CustomerPhone = local.CustomerPhone ?? string.Empty;
                    DeliveryAddress = local.DeliveryAddress ?? string.Empty;
                    DeliveryNotes = local.DeliveryNotes ?? string.Empty;
                }

                foreach (var line in local.Lines)
                {
                    Cart.Add(new CartItemViewModel(line));
                }
            }

            if (Mode == OrderBuilderMode.EditDraft && _context.OrderId is { } orderId)
            {
                var order = await _ordersApi.GetAsync(orderId);
                if (order.Success && order.Data is not null)
                {
                    _orderRowVersion = order.Data.RowVersion;
                    if (local is null || local.Mode != Mode)
                    {
                        GuestCount = order.Data.GuestCount;
                        foreach (var item in order.Data.Items.Where(i => i.Status != OrderItemStatus.Cancelled))
                        {
                            Cart.Add(new CartItemViewModel(new DraftLine
                            {
                                MenuItemId = item.MenuItemId,
                                Name = item.IsParcel && item.ItemName.EndsWith(" (Parcel)", StringComparison.Ordinal) ? item.ItemName[..^" (Parcel)".Length] : item.ItemName,
                                // An older line folded the packaging into UnitPrice; a per-line one did not.
                                UnitPrice = item.PackagingPerLine ? item.UnitPrice : item.UnitPrice - item.PackagingCharge,
                                IsParcel = item.IsParcel,
                                PackagingCharge = item.PackagingCharge,
                                SeatCode = item.SeatCode,
                                Quantity = item.Quantity,
                                Notes = item.Notes,
                                ModifierOptionIds = item.Modifiers.Select(m => m.ModifierOptionId).ToList(),
                                ModifierNames = item.Modifiers.Select(m => m.Name).ToList(),
                                ModifierTotal = item.Modifiers.Sum(m => m.PriceDelta),
                                PortionId = item.PortionId,
                                PortionName = item.PortionName,
                                PortionQuantity = item.PortionQuantity,
                                PortionUnit = item.PortionUnit,
                            }));
                        }
                    }
                }
                else
                {
                    ErrorMessage = order.Message;
                }
            }

            ResolvePortions();
        }
        finally
        {
            _restoring = false;
        }

        // The restore itself is not the waiter changing the items: a recovered draft keeps its "check before sending" mark.
        _justRestored = true;
        OnCartChanged();
        _justRestored = false;
    }

    // A draft waiting for its send to be confirmed is never "stale": it may have reached the kitchen and must keep its key. Drafts without a
    // stamp (older ones, takeaway) and servers that send none are not judged.
    private bool IsFromAPreviousParty(LocalDraft draft) =>
        draft.PendingKey is null && _context.OrderId is null && OrderType == OrderType.DineIn && !string.IsNullOrEmpty(_tableStamp)
        && !string.IsNullOrEmpty(draft.OccupancyStamp) && draft.OccupancyStamp != _tableStamp;

    private void OnCartChanged()
    {
        foreach (var line in Cart)
        {
            line.PropertyChanged -= OnLineChanged;
            line.PropertyChanged += OnLineChanged;
        }

        OnPropertyChanged(nameof(ItemCount));
        OnPropertyChanged(nameof(ApproxTotal));
        OnPropertyChanged(nameof(NewSubtotal));
        OnPropertyChanged(nameof(NewSubtotalText));
        OnPropertyChanged(nameof(CombinedEstimate));
        OnPropertyChanged(nameof(CombinedEstimateText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(IsCartEmpty));
        RefreshSeatOwners();
        if (!_restoring && !_justRestored)
        {
            DraftNeedsReview = false;
            _lastError = null;
        }

        SaveLocalDraft();
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CartItemViewModel.Quantity) or nameof(CartItemViewModel.Notes) or nameof(CartItemViewModel.IsParcel) or nameof(CartItemViewModel.SeatCode)
            or nameof(CartItemViewModel.UnitPrice) or nameof(CartItemViewModel.ModifierTotal) or nameof(CartItemViewModel.PortionId) or nameof(CartItemViewModel.ModifierOptionIds))
        {
            OnCartChanged();
        }
    }

    // spentKey: this screen's own pending key, just refused definitively; it frees the slot for new work.
    private void SaveLocalDraft(Guid? spentKey = null)
    {
        var draftKey = CurrentDraftKey;
        if (_restoring || draftKey is { Kind: DraftKind.DineInNew, TableId: null or 0 })
        {
            return;
        }

        var saved = Cart.Count == 0 && _pendingKey is null
            ? _drafts.TryDelete(draftKey, spentKey)
            : _drafts.TrySave(
                new LocalDraft
                {
                    Key = draftKey,
                    OrderType = OrderType,
                    CustomerName = CustomerName,
                    CustomerPhone = CustomerPhone,
                    DeliveryAddress = DeliveryAddress,
                    DeliveryNotes = DeliveryNotes,
                    NeedsReview = DraftNeedsReview,
                    OccupancyStamp = _draftStamp ??= _tableStamp,
                    TableId = draftKey.TableId ?? 0,
                    TableCode = _context.TableCode,
                    Mode = _context.Mode,
                    OrderId = _context.OrderId,
                    OrderNumber = _context.OrderNumber,
                    GuestCount = GuestCount,
                    PendingKey = _pendingKey,
                    PendingRequest = _pendingRequest,
                    PendingIsAppend = _pendingIsAppend,
                    PendingKind = _pendingKind,
                    LastError = _lastError,
                    Lines = Cart.Select(c => c.ToLine()).ToList(),
                },
                spentKey);
        if (!saved && !_slotBusyWarned)
        {
            // Another order that shares this draft slot (this table, or takeaway) is still waiting for confirmation and
            // must keep its key: say so instead of silently losing either order.
            _slotBusyWarned = true;
            _notifications.Warning("Another order here is still waiting for confirmation, so these items are not saved on this terminal yet. Open that order and retry it first.");
        }
    }

    [RelayCommand]
    private void TogglePin(MenuTileViewModel? tile)
    {
        if (tile is null)
        {
            return;
        }

        var pins = _preferences.PinnedItemIds.ToList();
        if (!pins.Remove(tile.Item.Id))
        {
            pins.Add(tile.Item.Id);
        }

        _preferences.PinnedItemIds = pins;
        BuildMenu();
    }

    // Counts one more send of every distinct item in the cart; the store keeps only the most-ordered MaxTrackedItems.
    private void RecordOrdered()
    {
        var counts = _preferences.ItemOrderCounts.ToDictionary(p => p.Key, p => p.Value);
        foreach (var id in Cart.Select(c => c.MenuItemId).Distinct())
        {
            counts[id] = counts.GetValueOrDefault(id) + 1;
        }

        if (counts.Count > MaxTrackedItems)
        {
            counts = counts.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(MaxTrackedItems).ToDictionary(p => p.Key, p => p.Value);
        }

        _preferences.ItemOrderCounts = counts;
    }

    // Pinned items first (in pin order), then the most-ordered ones on this terminal; only items still on the menu.
    private List<MenuEntryDto> FavouriteItems(MenuDto menu)
    {
        var byId = Pool(menu).ToDictionary(i => i.Id);
        var pinned = _preferences.PinnedItemIds.Where(byId.ContainsKey).Distinct().ToList();
        var frequent = _preferences.ItemOrderCounts
            .Where(p => p.Value > 0 && byId.ContainsKey(p.Key) && !pinned.Contains(p.Key))
            .OrderByDescending(p => p.Value)
            .ThenBy(p => byId[p.Key].Name, StringComparer.OrdinalIgnoreCase)
            .Take(MostOrderedCount)
            .Select(p => p.Key);
        return pinned.Concat(frequent).Select(id => byId[id]).ToList();
    }

    private async Task LoadFrequentAsync()
    {
        if (_floorApi is null)
        {
            return;
        }

        try
        {
            var result = await _floorApi.GetFrequentItemsAsync();
            _frequentIds = result is { Success: true, Data: { } rows } ? rows.OrderByDescending(r => r.Quantity).Select(r => r.MenuItemId).ToList() : new List<int>();
        }
        catch (Exception)
        {
            _frequentIds = new List<int>();
        }
    }

    private List<MenuEntryDto> FrequentItems(MenuDto menu)
    {
        var byId = Pool(menu).ToDictionary(i => i.Id);
        return _frequentIds.Where(byId.ContainsKey).Distinct().Select(id => byId[id]).ToList();
    }

    private void OnMenuChanged(object? sender, EventArgs e) => BuildMenu();

    // No dishes at all (a new install before the menu is entered or imported): say so instead of an empty area.
    public bool IsMenuEmpty => _menuCache.Menu is null || _menuCache.Menu.Items.Count == 0;

    [RelayCommand]
    private async Task RefreshMenuAsync()
    {
        if (await _menuCache.RefreshAsync())
        {
            BuildMenu();
        }
    }

    private void BuildMenu()
    {
        var menu = _menuCache.Menu;
        var selectedId = SelectedCategory?.Id;
        var wanted = new List<MenuCategoryDto>();
        if (menu is not null && FavouriteItems(menu).Count > 0)
        {
            wanted.Add(new MenuCategoryDto(FavouritesCategoryId, FavouritesName, -1));
        }

        if (menu is not null && FrequentItems(menu).Count > 0)
        {
            wanted.Add(new MenuCategoryDto(FrequentCategoryId, FrequentName, -1));
        }

        if (menu is not null && IsQuickBill)
        {
            var quickCategories = Pool(menu).Select(i => i.CategoryId).ToHashSet();
            wanted.AddRange(menu.Categories.Where(c => quickCategories.Contains(c.Id)));
        }
        else
        {
            wanted.AddRange(menu?.Categories ?? Array.Empty<MenuCategoryDto>());
        }

        // PF4: a stock patch or a small menu edit usually leaves the category list as it was; rebuilding it would drop the
        // selection and rebuild the tiles two or three times for nothing.
        if (!Categories.SequenceEqual(wanted))
        {
            Categories.Clear();
            foreach (var category in wanted)
            {
                Categories.Add(category);
            }

            SelectedCategory = Categories.FirstOrDefault(c => c.Id == selectedId) ?? Categories.FirstOrDefault();
        }

        ShowItems();
        OnPropertyChanged(nameof(IsMenuEmpty));
    }

    private void ShowItems()
    {
        if (_menuCache.Menu is not { } menu)
        {
            Items.Clear();
            return;
        }

        IEnumerable<MenuEntryDto> source;
        var query = SearchText.Trim();
        if (query.Length > 0)
        {
            source = Pool(menu)
                .Where(i => i.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (i.Code?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                // Short code first (Phase 7 WT3): exact code, then code prefix, then menu order.
                .OrderBy(i => string.Equals(i.Code, query, StringComparison.OrdinalIgnoreCase) ? 0 : (i.Code?.StartsWith(query, StringComparison.OrdinalIgnoreCase) ?? false) ? 1 : 2)
                .ThenBy(i => i.SortOrder);
        }
        else if (SelectedCategory is null)
        {
            Items.Clear();
            return;
        }
        else if (SelectedCategory.Id == FavouritesCategoryId)
        {
            source = FavouriteItems(menu);
        }
        else if (SelectedCategory.Id == FrequentCategoryId)
        {
            source = FrequentItems(menu);
        }
        else
        {
            source = Pool(menu).Where(i => i.CategoryId == SelectedCategory.Id);
        }

        var pins = _preferences.PinnedItemIds;
        var tiles = new List<MenuTileViewModel>();
        foreach (var item in source)
        {
            // A tile is rebuilt only when its dish changed (a stock patch replaces just the dishes it touches): the other
            // tiles, and their pictures, are reused, so a menu update or a new search does not re-create a thousand cards.
            if (!_tiles.TryGetValue(item.Id, out var tile) || !ReferenceEquals(tile.Item, item))
            {
                var previous = tile;
                tile = new MenuTileViewModel(item, $"{_currency}{item.Price.ToString("N2", CultureInfo.CurrentCulture)}") { ShowNoKitchen = !item.RequiresPreparation && !IsQuickBill };
                if (previous is not null && previous.ImageFile is not null && previous.Item.ImageUrl == item.ImageUrl)
                {
                    tile.ImageFile = previous.ImageFile;
                    tile.ImageRequested = true;
                }

                _tiles[item.Id] = tile;
            }

            tile.IsPinned = pins.Contains(item.Id);
            tiles.Add(tile);
        }

        Items.ReplaceAll(tiles);
        foreach (var tile in tiles)
        {
            if (!tile.ImageRequested)
            {
                tile.ImageRequested = true;
                _ = LoadImageAsync(tile);
            }
        }
    }

    private async Task LoadImageAsync(MenuTileViewModel tile) => tile.ImageFile = await _menuCache.GetImageFileAsync(tile.Item.ImageUrl);
}
