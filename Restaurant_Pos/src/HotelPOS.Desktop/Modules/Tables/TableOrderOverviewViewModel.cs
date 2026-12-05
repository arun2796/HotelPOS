using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Orders;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Services.Api;

namespace HotelPOS.Desktop.Modules.Tables;

public sealed record OverviewSectionFilter(int? SectionId, string Name);

public sealed record OverviewStatusFilter(TableStatus? Status, string Name);

public sealed record OverviewSeatGroupViewModel(string Text, StatusDisplay Display);

public sealed partial class OverviewItemViewModel : ObservableObject
{
    public OverviewItemViewModel(TableOverviewItemDto dto)
    {
        DisplayName = string.IsNullOrEmpty(dto.Modifiers) ? dto.DisplayName : $"{dto.DisplayName} ({dto.Modifiers})";
        PortionText = string.IsNullOrWhiteSpace(dto.PortionName) ? "Standard" : dto.PortionName!;
        SeatText = string.IsNullOrWhiteSpace(dto.SeatCode) ? "Table" : $"Seat {dto.SeatCode}";
        QuantityText = dto.Quantity.ToString(CultureInfo.CurrentCulture);
        UnitPriceText = Money.Format(dto.UnitPrice);
        LineTotalText = Money.Format(dto.LineTotal);
        ParcelText = dto.IsParcel && dto.PackagingCharge > 0 ? $"Parcel +{Money.Format(dto.PackagingCharge)}{(dto.PackagingPerLine ? string.Empty : "/ea")}" : (dto.IsParcel ? "Parcel" : string.Empty);
        HasParcel = dto.IsParcel;
        IsCancelled = dto.Status == OrderItemStatus.Cancelled;
        KitchenText = IsCancelled ? "Cancelled" : (dto.KitchenStatus?.ToString() ?? dto.Status.ToString());
        KitchenDisplay = IsCancelled
            ? new StatusDisplay("Cancelled", StatusTone.Neutral, "x")
            : dto.KitchenStatus is { } ks
                ? StatusPresentation.For(ks)
                : StatusPresentation.For(dto.Status);
    }

    public string DisplayName { get; }
    public string PortionText { get; }
    public string SeatText { get; }
    public string QuantityText { get; }
    public string UnitPriceText { get; }
    public string LineTotalText { get; }
    public string ParcelText { get; }
    public bool HasParcel { get; }
    public bool IsCancelled { get; }
    public string KitchenText { get; }
    public StatusDisplay KitchenDisplay { get; }
}

public sealed partial class OverviewOrderViewModel : ObservableObject
{
    public OverviewOrderViewModel(TableOverviewOrderDto dto, DateTime serverNowUtc)
    {
        OrderId = dto.OrderId;
        OrderNumber = dto.OrderNumber;
        Title = $"#{dto.OrderNumber} · {dto.WaiterName}";
        WaiterName = dto.WaiterName;
        GuestText = Plural.Count(dto.GuestCount, "guest");
        OrderDisplay = StatusPresentation.For(dto.Status);
        KitchenStatusSummary = dto.KitchenStatusSummary;
        BillStatus = dto.BillStatus;
        PaymentStatus = dto.PaymentStatus;
        DurationText = FormatDuration(dto.OpenedAtUtc, serverNowUtc);
        ValueKindLabel = dto.HasFinalizedOrOpenBills ? "Billed" : "Est. unbilled";
        FoodValueText = Money.Format(dto.FoodValue);
        ParcelChargesText = Money.Format(dto.ParcelCharges);
        DiscountsText = Money.Format(dto.Discounts);
        GstAmountText = Money.Format(dto.GstAmount);
        TotalOrderValueText = Money.Format(dto.TotalOrderValue);
        PaidAmountText = Money.Format(dto.PaidAmount);
        OutstandingAmountText = Money.Format(dto.OutstandingAmount);

        SeatGroups = dto.SeatGroups
            .Select(g => new OverviewSeatGroupViewModel(
                $"Seat {g.SeatCode} ({g.Quantity}) · {(g.KitchenStatus?.ToString() ?? "Unsent")}",
                g.KitchenStatus is { } ks ? StatusPresentation.For(ks) : StatusPresentation.For(OrderStatus.Draft)))
            .ToList();
        HasSeatGroups = SeatGroups.Count > 0;

        Items = dto.Items.Select(i => new OverviewItemViewModel(i)).ToList();
    }

    public int OrderId { get; }
    public int OrderNumber { get; }
    public string Title { get; }
    public string WaiterName { get; }
    public string GuestText { get; }
    public StatusDisplay OrderDisplay { get; }
    public string KitchenStatusSummary { get; }
    public string BillStatus { get; }
    public string PaymentStatus { get; }
    public string DurationText { get; }
    public string ValueKindLabel { get; }
    public string FoodValueText { get; }
    public string ParcelChargesText { get; }
    public string DiscountsText { get; }
    public string GstAmountText { get; }
    public string TotalOrderValueText { get; }
    public string PaidAmountText { get; }
    public string OutstandingAmountText { get; }
    public IReadOnlyList<OverviewSeatGroupViewModel> SeatGroups { get; }
    public bool HasSeatGroups { get; }
    public IReadOnlyList<OverviewItemViewModel> Items { get; }

    private static string FormatDuration(DateTime openedAtUtc, DateTime serverNowUtc)
    {
        var minutes = Math.Max(0, (int)(serverNowUtc - openedAtUtc).TotalMinutes);
        return minutes < 60
            ? $"{minutes} min"
            : string.Create(CultureInfo.CurrentCulture, $"{minutes / 60} h {minutes % 60:00} min");
    }
}

public sealed partial class OverviewTableRowViewModel : ObservableObject
{
    private readonly Action<OverviewTableRowViewModel> _onSelectionChanged;
    private readonly Func<int, Task> _openTable;

    public OverviewTableRowViewModel(
        TableOverviewRowDto dto,
        DateTime serverNowUtc,
        bool isSelected,
        bool isExpanded,
        Action<OverviewTableRowViewModel> onSelectionChanged,
        Func<int, Task> openTable)
    {
        Data = dto;
        _onSelectionChanged = onSelectionChanged;
        _openTable = openTable;
        _isSelected = isSelected;
        _isExpanded = isExpanded;
        StatusDisplay = StatusPresentation.For(dto.TableStatus);
        Orders = dto.Orders.Select(o => new OverviewOrderViewModel(o, serverNowUtc)).ToList();
    }

    public TableOverviewRowDto Data { get; }

    public int TableId => Data.TableId;
    public string TableLabel => Data.MergedTableCodes.Count > 0
        ? $"{Data.TableCode} + {string.Join(", ", Data.MergedTableCodes)}"
        : Data.TableCode;
    public string SectionName => Data.SectionName;
    public StatusDisplay StatusDisplay { get; }
    public string MergeNote => Data.MergedIntoTableCode is { } host ? $"Merged into {host}" : string.Empty;
    public bool HasMergeNote => MergeNote.Length > 0;
    public int GuestCount => Data.GuestCount;
    public int ActiveOrderCount => Data.ActiveOrderCount;
    public string WaiterSummary => Data.AssignedWaiterSummary;
    public string KitchenSummary => Data.KitchenStatusSummary;
    public string BillStatusSummary => Data.BillStatusSummary;
    public string PaymentStatusSummary => Data.PaymentStatusSummary;
    public string FoodValueText => Money.Format(Data.FoodValue);
    public string ParcelChargesText => Money.Format(Data.ParcelCharges);
    public string GstAmountText => Money.Format(Data.GstAmount);
    public string TotalOrderValueText => Money.Format(Data.TotalOrderValue);
    public string ValueQualifier => Data.EstimatedUnbilledValue > 0 && Data.BilledTotalValue > 0
        ? "Billed + Est."
        : Data.BilledTotalValue > 0
            ? "Billed"
            : Data.EstimatedUnbilledValue > 0
                ? "Est. unbilled"
                : "—";
    public string PaidAmountText => Money.Format(Data.PaidAmount);
    public string OutstandingAmountText => Money.Format(Data.OutstandingAmount);
    public IReadOnlyList<OverviewOrderViewModel> Orders { get; }
    public bool HasOrders => Orders.Count > 0;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandGlyph))]
    private bool _isExpanded;

    public string ExpandGlyph => IsExpanded ? "▲" : "▼";

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged(this);

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private Task OpenTableAsync() => _openTable(TableId);
}

/// <summary>
/// HPOS-F003: Live Desktop multi-table Order Overview inside the Tables module. Every summary card figure comes
/// directly from <see cref="IFloorApi.GetTableOverviewAsync"/> without independent WPF financial math.
/// </summary>
public sealed partial class TableOrderOverviewViewModel : ViewModelBase
{
    private readonly IFloorApi _floorApi;
    private readonly Func<int, Task> _openTable;
    private readonly HashSet<int> _selectedIds = new();
    private readonly HashSet<int> _expandedIds = new();
    private List<TableOverviewRowDto> _allRows = new();
    private DateTime _serverNowUtc = DateTime.UtcNow;
    private bool _suppressSelectionCallback;

    public TableOrderOverviewViewModel(IFloorApi floorApi, Func<int, Task> openTable)
    {
        _floorApi = floorApi;
        _openTable = openTable;

        StatusFilters = new[]
        {
            new OverviewStatusFilter(null, "All statuses"),
            new OverviewStatusFilter(TableStatus.Available, "Available"),
            new OverviewStatusFilter(TableStatus.Occupied, "Occupied"),
            new OverviewStatusFilter(TableStatus.Ordering, "Ordering"),
            new OverviewStatusFilter(TableStatus.Preparing, "Preparing"),
            new OverviewStatusFilter(TableStatus.Ready, "Ready"),
            new OverviewStatusFilter(TableStatus.Billing, "Billing"),
            new OverviewStatusFilter(TableStatus.OutOfService, "Out of service"),
        };
        _selectedStatusFilter = StatusFilters[0];
        SectionFilters.Add(new OverviewSectionFilter(null, "All sections"));
        _selectedSectionFilter = SectionFilters[0];
        ApplySummary(new TableOverviewSummaryDto());
    }

    public ObservableCollection<OverviewSectionFilter> SectionFilters { get; } = new();
    public IReadOnlyList<OverviewStatusFilter> StatusFilters { get; }
    public ObservableCollection<OverviewTableRowViewModel> Rows { get; } = new();

    [ObservableProperty]
    private OverviewSectionFilter? _selectedSectionFilter;

    [ObservableProperty]
    private OverviewStatusFilter? _selectedStatusFilter;

    [ObservableProperty]
    private string _search = string.Empty;

    [ObservableProperty]
    private int _selectedTableCount;

    [ObservableProperty]
    private int _activeTableCount;

    [ObservableProperty]
    private int _guestCount;

    [ObservableProperty]
    private int _activeOrderCount;

    [ObservableProperty]
    private string _foodValueText = Money.Format(0m);

    [ObservableProperty]
    private string _parcelChargesText = Money.Format(0m);

    [ObservableProperty]
    private string _discountsText = Money.Format(0m);

    [ObservableProperty]
    private string _gstAmountText = Money.Format(0m);

    [ObservableProperty]
    private string _totalOrderValueText = Money.Format(0m);

    [ObservableProperty]
    private string _totalBreakdownText = "Billed: ₹0.00 · Est. unbilled: ₹0.00";

    [ObservableProperty]
    private string _paidAmountText = Money.Format(0m);

    [ObservableProperty]
    private string _outstandingAmountText = Money.Format(0m);

    public bool HasRows => Rows.Count > 0;
    public bool HasNoRows => Rows.Count == 0 && !IsBusy;

    public async Task RefreshAsync()
    {
        await ExecuteAsync(async () =>
        {
            var result = await _floorApi.GetTableOverviewAsync(_selectedIds.ToList());
            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.IsConnectionFailure
                    ? "Connection unavailable. Order overview will refresh when the server is back."
                    : result.Message;
                return;
            }

            ErrorMessage = null;
            ApplyOverview(result.Data);
        });
    }

    internal void ApplyOverview(TableOrderOverviewDto data)
    {
        _serverNowUtc = data.ServerTimeUtc;
        _allRows = data.Tables.ToList();
        var validIds = _allRows.Select(r => r.TableId).ToHashSet();
        _selectedIds.IntersectWith(validIds);
        _expandedIds.IntersectWith(validIds);

        RebuildSectionFilters();
        RebuildRows();
        ApplySummary(data.Summary);
    }

    [RelayCommand]
    private async Task SelectAllAsync()
    {
        _suppressSelectionCallback = true;
        try
        {
            _selectedIds.Clear();
            foreach (var row in Rows)
            {
                row.IsSelected = true;
                _selectedIds.Add(row.TableId);
            }
        }
        finally
        {
            _suppressSelectionCallback = false;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ClearSelectionAsync()
    {
        _suppressSelectionCallback = true;
        try
        {
            _selectedIds.Clear();
            foreach (var row in Rows)
            {
                row.IsSelected = false;
            }
        }
        finally
        {
            _suppressSelectionCallback = false;
        }

        await RefreshAsync();
    }

    partial void OnSelectedSectionFilterChanged(OverviewSectionFilter? value) => RebuildRows();

    partial void OnSelectedStatusFilterChanged(OverviewStatusFilter? value) => RebuildRows();

    partial void OnSearchChanged(string value) => RebuildRows();

    private void OnRowSelectionChanged(OverviewTableRowViewModel row)
    {
        if (row.IsSelected)
        {
            _selectedIds.Add(row.TableId);
        }
        else
        {
            _selectedIds.Remove(row.TableId);
        }

        if (!_suppressSelectionCallback)
        {
            _ = RefreshAsync();
        }
    }

    private void RebuildSectionFilters()
    {
        var currentId = SelectedSectionFilter?.SectionId;
        SectionFilters.Clear();
        SectionFilters.Add(new OverviewSectionFilter(null, "All sections"));
        foreach (var sec in _allRows
            .Select(r => new { r.SectionId, r.SectionName })
            .Distinct()
            .OrderBy(s => s.SectionName, StringComparer.OrdinalIgnoreCase))
        {
            SectionFilters.Add(new OverviewSectionFilter(sec.SectionId, sec.SectionName));
        }

        SelectedSectionFilter = SectionFilters.FirstOrDefault(s => s.SectionId == currentId) ?? SectionFilters[0];
    }

    private void RebuildRows()
    {
        _suppressSelectionCallback = true;
        try
        {
            foreach (var existing in Rows)
            {
                if (existing.IsExpanded)
                {
                    _expandedIds.Add(existing.TableId);
                }
                else
                {
                    _expandedIds.Remove(existing.TableId);
                }
            }

            Rows.Clear();
            var sectionId = SelectedSectionFilter?.SectionId;
            var status = SelectedStatusFilter?.Status;
            var term = Search.Trim();

            var filtered = _allRows.Where(r =>
            {
                if (sectionId is { } sec && r.SectionId != sec)
                {
                    return false;
                }

                if (status is { } st && r.TableStatus != st)
                {
                    return false;
                }

                if (term.Length == 0)
                {
                    return true;
                }

                if (r.TableCode.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (r.TableName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                    || r.SectionName.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || r.AssignedWaiterSummary.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                return r.Orders.Any(o =>
                    o.OrderNumber.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.OrdinalIgnoreCase)
                    || o.WaiterName.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || o.Items.Any(i => i.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)));
            });

            foreach (var dto in filtered)
            {
                Rows.Add(new OverviewTableRowViewModel(
                    dto,
                    _serverNowUtc,
                    _selectedIds.Contains(dto.TableId),
                    _expandedIds.Contains(dto.TableId),
                    OnRowSelectionChanged,
                    _openTable));
            }
        }
        finally
        {
            _suppressSelectionCallback = false;
            OnPropertyChanged(nameof(HasRows));
            OnPropertyChanged(nameof(HasNoRows));
        }
    }

    private void ApplySummary(TableOverviewSummaryDto summary)
    {
        SelectedTableCount = summary.SelectedTableCount;
        ActiveTableCount = summary.ActiveTableCount;
        GuestCount = summary.GuestCount;
        ActiveOrderCount = summary.ActiveOrderCount;
        FoodValueText = Money.Format(summary.FoodValue);
        ParcelChargesText = Money.Format(summary.ParcelCharges);
        DiscountsText = Money.Format(summary.Discounts);
        GstAmountText = Money.Format(summary.GstAmount);
        TotalOrderValueText = Money.Format(summary.TotalOrderValue);
        TotalBreakdownText = $"Billed: {Money.Format(summary.BilledTotalValue)} · Est. unbilled: {Money.Format(summary.EstimatedUnbilledValue)}";
        PaidAmountText = Money.Format(summary.PaidAmount);
        OutstandingAmountText = Money.Format(summary.OutstandingAmount);
    }
}
