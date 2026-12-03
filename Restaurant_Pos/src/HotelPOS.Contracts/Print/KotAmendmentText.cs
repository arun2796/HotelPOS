using HotelPOS.Contracts.Enums;

namespace HotelPOS.Contracts.Print;

// PRN-005: one line of a CANCEL / AMEND slip as the kitchen reads it, the same on paper, PDF and screen.
public static class KotAmendmentText
{
    public static string Describe(KotAmendmentLine line) => line.Kind switch
    {
        AmendKind.Cancel => $"CANCEL {line.OldQuantity} x {line.Name}",
        AmendKind.QtyReduce => $"{line.Name}: MAKE {line.NewQuantity} (was {line.OldQuantity})",
        AmendKind.NoteFix => $"{line.Name}: NOTE {(string.IsNullOrWhiteSpace(line.NewNote) ? "(none)" : line.NewNote)}",
        AmendKind.ModifierFix => $"{line.Name}: {line.NewNote}",
        _ => line.Name,
    };
}
