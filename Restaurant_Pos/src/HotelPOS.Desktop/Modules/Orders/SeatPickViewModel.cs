using CommunityToolkit.Mvvm.ComponentModel;

namespace HotelPOS.Desktop.Modules.Orders;

// One seat chip of the order builder. Free: nobody has ordered for it. Taken: it belongs to a seat group that already has
// dishes (tap it to add more; a chair of an older multi-seat group adds to that whole group). Selected: the next dishes are for it.
public sealed partial class SeatPickViewModel : ObservableObject
{
    public SeatPickViewModel(string code, bool qualifyWithTable = false)
    {
        Code = code;
        _qualify = qualifyWithTable;
    }

    private readonly bool _qualify;

    public string Code { get; }

    // Client UAT 2026-12-09 (merged tables): the chip used to read "A", "B"... - the same letters as the bills of a shared table, so a waiter who tapped "A"
    // to add to Bill A only tagged dishes for seat A and a new Bill B was created. A seat is a number now ("Seat 1"), named by its table
    // once the seats of joined tables are listed ("T02 Seat 1"); a taken seat carries a dot. The stored code (T01A) is unchanged.
    public string Label => SeatName + (IsTaken ? " ●" : string.Empty);

    public string SeatName
    {
        get
        {
            if (Code.Length == 0 || !char.IsLetter(Code[^1]))
            {
                return Code;
            }

            var number = char.ToUpperInvariant(Code[^1]) - 'A' + 1;
            return _qualify ? $"{Code[..^1]} Seat {number}" : $"Seat {number}";
        }
    }

    public string ToolTipText => OwnerGroup is { } group
        ? group == Code
            ? $"{SeatName} ({Code}) · already has dishes. Tap to add more. A seat tags dishes; it is not a bill."
            : $"{SeatName} ({Code}) · already has dishes with the group {group}. Tap to add to that group."
        : IsOn ? $"{SeatName} ({Code}) · selected" : $"{SeatName} ({Code}) · dishes for this seat. A seat tags dishes; it is not a bill.";

    // The seat group that already has dishes for this seat ("T01A+B"); null while the seat is free.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTaken), nameof(Label), nameof(ToolTipText))]
    private string? _ownerGroup;

    public bool IsTaken => OwnerGroup is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private bool _isOn;
}
