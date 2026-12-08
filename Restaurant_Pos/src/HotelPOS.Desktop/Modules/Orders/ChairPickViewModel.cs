using CommunityToolkit.Mvvm.ComponentModel;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;

namespace HotelPOS.Desktop.Modules.Orders;

// One chair tile of the new-order screen (Phase 4): "T05-C3" with its state. Only a free chair can be chosen; a chair another
// group sits on, a paid group that has not left, a reserved or a chair being cleaned shows its state and stays disabled.
public sealed partial class ChairPickViewModel : ObservableObject
{
    public ChairPickViewModel(ChairDto chair, string tableCode)
    {
        Id = chair.Id;
        Number = chair.Number;
        Status = chair.Status;
        BillLetter = chair.BillLetter;
        Label = ChairDto.LabelFor(string.IsNullOrEmpty(chair.TableCode) ? tableCode : chair.TableCode, chair.Number);
    }

    public int Id { get; }

    public int Number { get; }

    public ChairStatus Status { get; }

    public string? BillLetter { get; }

    // "T05-C3": the table code qualifies the number so two tables of a joined party never read alike.
    public string Label { get; }

    public string Text => $"C{Number}";

    public bool IsSelectable => Status == ChairStatus.Free;

    // What a screen reader announces for the chair in the picker list (UI Automation uses ToString): "Chair T01-C3 · free".
    public override string ToString() => ToolTipText;

    public string StatusText => ChairDto.StatusLabel(Status);

    public string ToolTipText => IsSelectable
        ? $"Chair {Label} · free"
        : $"Chair {Label} · {StatusText}{(string.IsNullOrEmpty(BillLetter) ? string.Empty : $" (bill {BillLetter})")}";

    [ObservableProperty]
    private bool _isSelected;
}
