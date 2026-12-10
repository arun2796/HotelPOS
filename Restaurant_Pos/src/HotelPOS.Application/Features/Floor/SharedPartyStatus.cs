using HotelPOS.Contracts.Enums;

namespace HotelPOS.Application.Features.Floor;

// Client UAT 2026-12-10 (merged tables): a table joined to another one for one party carries no order of its own, so its stored status
// stays a bare "Occupied" while the primary table moves through Ordering, Preparing, Ready and Billing. Every member of the party shows the
// progress of the shared order instead. This is the order's progress only: the chairs keep their own occupancy (free / occupied / paid),
// and a member that has an order of its own (its own status already says Ordering..Billing) or is cleaning / out of service keeps its own.
internal static class SharedPartyStatus
{
    public static TableStatus Project(TableStatus own, TableStatus? primary) =>
        primary is TableStatus.Ordering or TableStatus.Preparing or TableStatus.Ready or TableStatus.Billing
        && own is TableStatus.Occupied or TableStatus.Available
            ? primary.Value
            : own;
}
