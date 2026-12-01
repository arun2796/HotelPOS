using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Floor;

public sealed class WaitlistEntry : BaseEntity
{
    private WaitlistEntry()
    {
    }

    public WaitlistEntry(string customerName, string customerPhone, int guestCount, string? notes, DateTime nowUtc)
    {
        var name = customerName?.Trim() ?? string.Empty;
        var phone = customerPhone?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name) || name.Length > ReservationLimits.CustomerNameMaxLength)
        {
            throw new DomainException($"Customer name is required (max {ReservationLimits.CustomerNameMaxLength} chars).", ErrorCodes.ValidationError);
        }

        if (string.IsNullOrWhiteSpace(phone) || phone.Length > ReservationLimits.CustomerPhoneMaxLength)
        {
            throw new DomainException($"Customer phone is required (max {ReservationLimits.CustomerPhoneMaxLength} chars).", ErrorCodes.ValidationError);
        }

        if (guestCount < ReservationLimits.MinPartySize || guestCount > ReservationLimits.MaxPartySize)
        {
            throw new DomainException($"Guest count must be between {ReservationLimits.MinPartySize} and {ReservationLimits.MaxPartySize}.", ErrorCodes.ValidationError);
        }

        CustomerName = name;
        CustomerPhone = phone;
        GuestCount = guestCount;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        IsWaiting = true;
        CreatedAt = nowUtc;
    }

    public string CustomerName { get; private set; } = string.Empty;
    public string CustomerPhone { get; private set; } = string.Empty;
    public int GuestCount { get; private set; }
    public string? Notes { get; private set; }
    public bool IsWaiting { get; private set; }
    public int? AssignedTableId { get; private set; }
    public DateTime? SeatedAtUtc { get; private set; }
    public DateTime? CancelledAtUtc { get; private set; }

    public void Seat(int tableId, DateTime nowUtc)
    {
        if (!IsWaiting)
        {
            throw new DomainException("Waitlist entry is no longer waiting.", ErrorCodes.InvalidStateTransition);
        }

        IsWaiting = false;
        AssignedTableId = tableId;
        SeatedAtUtc = nowUtc;
        UpdatedAt = nowUtc;
    }

    public void Cancel(DateTime nowUtc)
    {
        if (!IsWaiting)
        {
            return;
        }

        IsWaiting = false;
        CancelledAtUtc = nowUtc;
        UpdatedAt = nowUtc;
    }
}
