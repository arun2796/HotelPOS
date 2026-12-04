namespace HotelPOS.Contracts.Enums;

// Why a group's chair link ended (persisted as its int; append only): paid, departed, moved to other chairs or another
// table, one guest left early, cancelled, consolidated into another order, or a draft hold expired.
public enum ChairReleaseReason
{
    Paid = 1,
    Departed = 2,
    Moved = 3,
    Left = 4,
    Cancelled = 5,
    Consolidated = 6,
    Expired = 7,
}
