namespace HotelPOS.Contracts.Enums;

// A group of joined tables (persisted as its int; append only): Active while the party is there, Closed once it left.
public enum TableGroupStatus
{
    Active = 1,
    Closed = 2,
}
