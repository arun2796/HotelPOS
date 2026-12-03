using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Presentation;
using HotelPOS.Contracts.Realtime;

namespace HotelPOS.Desktop.Modules.Tables;

public sealed partial class TableTileViewModel : ObservableObject
{
    public TableTileViewModel(TableDto table, DateTime stateTimestampUtc)
    {
        Id = table.Id;
        Apply(table, stateTimestampUtc);
    }

    public int Id { get; }

    [ObservableProperty]
    private string _code = string.Empty;

    [ObservableProperty]
    private string? _name;

    [ObservableProperty]
    private int _sectionId;

    [ObservableProperty]
    private string _sectionName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GuestsText), nameof(GuestsDetailText))]
    private int _capacity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(StatusLine), nameof(StatusIcon), nameof(IsAvailable), nameof(IsOccupied), nameof(GuestsText))]
    private TableStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GuestsText), nameof(GuestsDetailText))]
    private int? _guestCount;

    [ObservableProperty]
    private DateTime? _occupiedAtUtc;

    [ObservableProperty]
    private int? _currentOrderId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLine))]
    private int? _currentOrderNumber;

    // The customer groups (bill letters) seated here, as the last table map or table detail reported them.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveGroups), nameof(HasSeveralGroups), nameof(SeatedText))]
    private IReadOnlyList<BillLetterDto> _billLetters = Array.Empty<BillLetterDto>();

    // The table's chairs as the last table read or chair event left them (TC3): the tile says how many are seated and which bills.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SeatedText))]
    private IReadOnlyList<ChairDto> _chairs = Array.Empty<ChairDto>();

    private DateTime _chairsTimestampUtc;

    // "3/4 seated · A B"; empty while the table's chairs are not known.
    public string SeatedText => Chairs.Count == 0 ? string.Empty : TableDto.SummarizeSeating(Chairs, BillLetters, Capacity);

    public IReadOnlyList<BillLetterDto> ActiveGroups => BillLetters.Where(b => b.State != BillLetterState.Free).ToList();

    // With several groups there is no "the table's order": nothing opens by default (FLR-001).
    public bool HasSeveralGroups => ActiveGroups.Count > 1;

    // The open order's running amount; shown after the status on the cashier's tile.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLine), nameof(TotalText))]
    private decimal? _currentOrderTotal;

    public string TotalText => CurrentOrderTotal is > 0 ? HotelPOS.Desktop.Modules.Billing.Money.Format(CurrentOrderTotal.Value) : string.Empty;

    [ObservableProperty]
    private string _rowVersion = string.Empty;

    // Merge: a companion table points at the table whose party it joined; the primary lists its companions.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMerged), nameof(StatusLine), nameof(MergeText), nameof(HasMergeInfo))]
    private int? _mergedIntoTableId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLine), nameof(MergeText))]
    private string? _mergedIntoTableCode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCompanions), nameof(StatusLine), nameof(MergeText), nameof(HasMergeInfo))]
    private IReadOnlyList<string> _mergedTableCodes = Array.Empty<string>();

    // Joined tables (MT3): the group this table sits in, the shared order and the other tables, as one badge text.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JoinBadge), nameof(HasJoinBadge), nameof(MergeText))]
    private int? _tableGroupId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JoinBadge))]
    private int? _groupOrderNumber;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JoinBadge))]
    private IReadOnlyList<string> _groupTableCodes = Array.Empty<string>();

    public string JoinBadge => TableDto.FormatJoinBadge(TableGroupId, GroupOrderNumber, Code, GroupTableCodes);

    public bool HasJoinBadge => TableGroupId is not null;

    // "4A".."4D": the seats of this table, limited by its capacity.
    [ObservableProperty]
    private IReadOnlyList<string> _seatCodes = Array.Empty<string>();

    [ObservableProperty]
    private string _elapsedText = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpcomingReservation), nameof(ReservationText))]
    private HotelPOS.Contracts.Reservations.ReservationSummaryDto? _upcomingReservation;

    // Floor-plan geometry (Phase 22 P2); null until an administrator places the table.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaced))]
    private int? _posX;

    [ObservableProperty]
    private int? _posY;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CornerRadiusValue), nameof(PlanWidth))]
    private int? _width;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CornerRadiusValue), nameof(PlanHeight))]
    private int? _height;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CornerRadiusValue))]
    private TableShape? _shape;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RotationAngle))]
    private int? _rotation;

    public bool IsPlaced => PosX is not null && PosY is not null;

    public int PlanX => PosX ?? 0;

    public int PlanY => PosY ?? 0;

    public int PlanWidth => Width ?? 120;

    public int PlanHeight => Height ?? 80;

    public double RotationAngle => Rotation ?? 0;

    public System.Windows.CornerRadius CornerRadiusValue =>
        new(Shape == TableShape.Round ? Math.Min(PlanWidth, PlanHeight) / 2.0 : 8);

    public bool HasUpcomingReservation => UpcomingReservation is not null;

    public string ReservationText => UpcomingReservation is { } res
        ? $"Reserved {res.StartTimeUtc.ToLocalTime():t} ({res.PartySize})"
        : string.Empty;

    public DateTime StateTimestampUtc { get; private set; }

    public bool IsAvailable => Status == TableStatus.Available;

    public bool IsMerged => MergedIntoTableId is not null;

    public bool HasCompanions => MergedTableCodes.Count > 0;

    public bool HasMergeInfo => IsMerged || HasCompanions;

    public string MergeText => HasJoinBadge ? "Joined tables · " + JoinBadge : IsMerged
        ? $"Merged into table {MergedIntoTableCode}"
        : HasCompanions ? $"Merged with {string.Join(", ", MergedTableCodes)}" : string.Empty;

    public bool IsOccupied => Status == TableStatus.Occupied;

    public string StatusText => DescribeStatus(Status);

    /// <summary>Icon name from the single status map (StatusPresentation), drawn next to the status word on the tile.</summary>
    public string StatusIcon => StatusPresentation.For(Status).Icon;

    public string StatusLine => IsMerged
        ? $"Merged → {MergedIntoTableCode}"
        : (CurrentOrderNumber is { } number ? $"{StatusText} · #{number}" : StatusText)
            + (HasCompanions ? $" + {string.Join(",", MergedTableCodes)}" : string.Empty)
            + (TotalText.Length > 0 ? $" · {TotalText}" : string.Empty);

    /// <summary>
    /// What follows the status word once the tile shows a <c>StatusChip</c> for <see cref="Status"/>: the order number, merged companions and
    /// running total, or "Merged → T3". Empty when there is nothing to add.
    /// </summary>
    public string StatusDetail => IsMerged
        ? $"Merged → {MergedIntoTableCode}"
        : string.Join(" · ", new[]
        {
            CurrentOrderNumber is { } number ? $"#{number}" : null,
            HasCompanions ? $"+ {string.Join(",", MergedTableCodes)}" : null,
            TotalText.Length > 0 ? TotalText : null,
        }.Where(part => part is not null));

    // Every change that moves StatusLine moves the detail too, so the tile chip and its detail never disagree.
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(StatusLine))
        {
            OnPropertyChanged(nameof(StatusDetail));
        }
    }


    public string GuestsText => GuestCount is { } guests
        ? $"{guests} / {Capacity} guests"
        : $"{Capacity} seats";

    public string GuestsDetailText => GuestCount is { } guests
        ? $"{guests} of {Capacity} seats"
        : $"None · {Capacity} seats";

    public static string DescribeStatus(TableStatus status) => status switch
    {
        TableStatus.OutOfService => "Out of service",
        _ => status.ToString(),
    };

    public void Apply(TableDto table, DateTime stateTimestampUtc)
    {
        Code = table.Code;
        Name = table.Name;
        SectionId = table.SectionId;
        SectionName = table.SectionName;
        Capacity = table.Capacity;
        Status = table.Status;
        GuestCount = table.GuestCount;
        OccupiedAtUtc = table.OccupiedAtUtc;
        CurrentOrderId = table.CurrentOrderId;
        CurrentOrderNumber = table.CurrentOrderNumber;
        Chairs = table.Chairs;
        _chairsTimestampUtc = stateTimestampUtc > _chairsTimestampUtc ? stateTimestampUtc : _chairsTimestampUtc;
        BillLetters = table.BillLetters;
        CurrentOrderTotal = table.CurrentOrderTotal;
        UpcomingReservation = table.UpcomingReservation;
        RowVersion = table.RowVersion;
        MergedIntoTableId = table.MergedIntoTableId;
        MergedIntoTableCode = table.MergedIntoTableCode;
        MergedTableCodes = table.MergedTableCodes;
        TableGroupId = table.TableGroupId;
        GroupOrderNumber = table.GroupOrderNumber;
        GroupTableCodes = table.GroupTableCodes;
        SeatCodes = table.SeatCodes;
        PosX = table.PosX;
        PosY = table.PosY;
        Width = table.Width;
        Height = table.Height;
        Shape = table.Shape;
        Rotation = table.Rotation;
        OnPropertyChanged(nameof(PlanX));
        OnPropertyChanged(nameof(PlanY));
        if (stateTimestampUtc > StateTimestampUtc)
        {
            StateTimestampUtc = stateTimestampUtc;
        }
    }

    // Seated according to the last event but no order known yet: the map reads the table to learn the groups.
    public bool NeedsIdentity => CurrentOrderId is null && BillLetters.Count == 0
        && Status is not (TableStatus.Available or TableStatus.Cleaning or TableStatus.OutOfService or TableStatus.Occupied) && !IsMerged;

    // Takes the order identity and groups from a table read, leaving status and guests to the events.
    public void ApplyIdentity(TableDto table)
    {
        CurrentOrderId = table.CurrentOrderId;
        CurrentOrderNumber = table.CurrentOrderNumber;
        BillLetters = table.BillLetters;
        CurrentOrderTotal = table.CurrentOrderTotal;
    }

    // One chair changed (realtime): the tile follows it, so "3/4 seated" is right without a map reload. Older events are ignored.
    public bool Apply(ChairStatusChangedEvent change)
    {
        if (change.OccurredAtUtc < _chairsTimestampUtc || Chairs.All(c => c.Number != change.ChairNumber))
        {
            return false;
        }

        Chairs = Chairs.Select(c => c.Number != change.ChairNumber ? c : c with
        {
            Status = change.Status,
            BillLetter = change.Status == ChairStatus.Free || change.Status == ChairStatus.Cleaning ? null : change.BillLetter ?? c.BillLetter,
        }).ToList();
        _chairsTimestampUtc = change.OccurredAtUtc;
        return true;
    }

    public bool Apply(TableStatusChangedEvent change)
    {
        if (change.OccurredAtUtc < StateTimestampUtc)
        {
            return false;
        }

        Status = change.Status;
        GuestCount = change.GuestCount;
        OccupiedAtUtc = change.OccupiedAtUtc;
        // The public table event no longer says which order sits here (FLR-025): keep what the last map or table query said, and drop it
        // when nobody is seated any more. A table that just got seated asks the server for its (masked) groups: see NeedsIdentity.
        if (change.Status is TableStatus.Available or TableStatus.Cleaning or TableStatus.OutOfService)
        {
            CurrentOrderId = null;
            CurrentOrderNumber = null;
            CurrentOrderTotal = null;
            BillLetters = Array.Empty<BillLetterDto>();
        }

        MergedIntoTableId = change.MergedIntoTableId;
        MergedIntoTableCode = change.MergedIntoTableCode;
        MergedTableCodes = change.MergedTableCodes;
        if (!string.IsNullOrEmpty(change.EntityVersion))
        {
            RowVersion = change.EntityVersion;
        }

        StateTimestampUtc = change.OccurredAtUtc;
        return true;
    }

    public void UpdateElapsed(DateTime serverNowUtc)
    {
        if (OccupiedAtUtc is not { } since || Status is TableStatus.Available or TableStatus.OutOfService)
        {
            ElapsedText = string.Empty;
            return;
        }

        var minutes = Math.Max(0, (int)(serverNowUtc - since).TotalMinutes);
        ElapsedText = minutes < 60
            ? $"{minutes} min"
            : string.Create(CultureInfo.CurrentCulture, $"{minutes / 60} h {minutes % 60:00} min");
    }
}
