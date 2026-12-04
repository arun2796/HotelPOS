namespace HotelPOS.Contracts.Floor;

// Sent with CHAIR_CONFLICT (HTTP 409): which chairs somebody else got first, so the client can say "Chair T01-C3 was just taken".
public sealed record ChairConflictDto
{
    public string TableCode { get; init; } = string.Empty;
    public IReadOnlyList<int> ChairNumbers { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> ChairLabels { get; init; } = Array.Empty<string>();

    // Bill letter of the group that holds the first conflicting chair; null when the chair is blocked without a live group.
    public string? HeldByBillLetter { get; init; }
}
