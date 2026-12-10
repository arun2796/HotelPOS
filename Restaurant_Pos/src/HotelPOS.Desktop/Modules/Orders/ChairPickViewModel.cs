using CommunityToolkit.Mvvm.ComponentModel;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;

namespace HotelPOS.Desktop.Modules.Orders;

// One chair tile of the new-order screen (Phase 4): "T05-C3" with its state. Only a free chair can be chosen; a chair another
// group sits on, a paid group that has not left, a reserved or a chair being cleaned shows its state and stays disabled.
public sealed partial class ChairPickViewModel : ObservableObject
{
    // ownOrderId: the order being edited (a held draft): its own chairs stay ticked and may be given back or kept.
    // qualify: the picker lists the chairs of joined tables, so every chip names its table (T01-C1 and T02-C1 are two chairs).
    public ChairPickViewModel(ChairDto chair, string tableCode, int? ownOrderId = null, bool qualify = false)
    {
        Id = chair.Id;
        TableId = chair.TableId;
        Number = chair.Number;
        Status = chair.Status;
        BillLetter = chair.BillLetter;
        IsOwn = ownOrderId is { } own && chair.ActiveOrderId == own;
        Label = ChairDto.LabelFor(string.IsNullOrEmpty(chair.TableCode) ? tableCode : chair.TableCode, chair.Number);
        _qualify = qualify;
    }

    private readonly bool _qualify;

    // The physical chair (unique across every table); never the bare number, which repeats on each table.
    public int Id { get; }

    public int TableId { get; }

    public int Number { get; }

    public ChairStatus Status { get; }

    public string? BillLetter { get; }

    // The chair already belongs to the order being edited.
    public bool IsOwn { get; }

    // "T05-C3": the table code qualifies the number so two tables of a joined party never read alike.
    public string Label { get; }

    public string Text => _qualify ? Label : $"C{Number}";

    public bool IsSelectable => Status == ChairStatus.Free || IsOwn;

    // Free for anybody: the Add guests panel ticks only these (the bill's own chairs stay as they are there).
    public bool IsFree => Status == ChairStatus.Free && !IsOwn;

    // What a screen reader announces for the chair in the picker list (UI Automation uses ToString): "Chair T01-C3 · free".
    public override string ToString() => ToolTipText;

    public string StatusText => ChairDto.StatusLabel(Status);

    public string ToolTipText => IsOwn
        ? $"Chair {Label} · this order's chair"
        : IsSelectable
        ? $"Chair {Label} · free"
        : $"Chair {Label} · {StatusText}{(string.IsNullOrEmpty(BillLetter) ? string.Empty : $" (bill {BillLetter})")}";

    // Add guests panel (UAT 2026-12-10): each chip says its state in words and an icon, never by colour alone.
    // "On bill" = already this order's chair; "Selected" = newly ticked; "Free" = can be ticked; otherwise the chair's own state (Occupied, Reserved, Cleaning ...).
    public string PickStateText => IsOwn ? "On bill" : IsFree ? (IsSelected ? "Selected" : "Free") : StatusText;

    // Segoe MDL2 glyph: check = newly selected, person = on this bill, empty box = free, lock = taken or unavailable.
    public string PickIcon => IsOwn ? "" : IsFree ? (IsSelected ? "" : "") : "";

    // "C3": the chair number alone, for a chip that sits under its table's own heading.
    public string ShortLabel => $"C{Number}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PickStateText))]
    [NotifyPropertyChangedFor(nameof(PickIcon))]
    private bool _isSelected;
}
