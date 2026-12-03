namespace HotelPOS.Contracts.Enums;

// What an amendment changed on a line already with the kitchen (persisted as its int; append only).
public enum AmendKind
{
    Cancel = 1,
    QtyReduce = 2,
    NoteFix = 3,
    ModifierFix = 4,
}
