namespace HotelPOS.Contracts.Floor;

// One entry point for seating guests who have not ordered yet (walk-in, a booked reservation, a waitlist entry): the party
// gets its own empty draft order that holds real chairs. Chairs left empty are chosen for the party, lowest number first.
public sealed record SeatPartyRequest
{
    public int GuestCount { get; init; }
    public IReadOnlyList<int> ChairIds { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public int? ReservationId { get; init; }
    public int? WaitlistEntryId { get; init; }
    public string? Notes { get; init; }
}
