using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Floor;

// One chair held by one reservation for its time window (FLR-018). Start, end and status are copied from the reservation so the
// database can refuse two Booked rows for the same chair over overlapping times (exclusion constraint), whatever the code does.
// A reservation that names no chairs holds every chair of its table.
public sealed class ReservationChair : BaseEntity
{
    private ReservationChair()
    {
    }

    public ReservationChair(int reservationId, int chairId, DateTime startTimeUtc, DateTime endTimeUtc, ReservationStatus status)
    {
        ReservationId = reservationId;
        ChairId = chairId;
        StartTimeUtc = startTimeUtc;
        EndTimeUtc = endTimeUtc;
        Status = status;
    }

    public ReservationChair(Reservation reservation, Chair chair)
    {
        Reservation = reservation;
        ReservationId = reservation.Id;
        Chair = chair;
        ChairId = chair.Id;
        StartTimeUtc = reservation.StartTimeUtc;
        EndTimeUtc = reservation.EndTimeUtc;
        Status = reservation.Status;
    }

    public int ReservationId { get; private set; }
    public Reservation? Reservation { get; private set; }
    public int ChairId { get; private set; }
    public Chair? Chair { get; private set; }
    public DateTime StartTimeUtc { get; private set; }
    public DateTime EndTimeUtc { get; private set; }
    public ReservationStatus Status { get; private set; }

    public void SetStatus(ReservationStatus status) => Status = status;

    public void Reschedule(DateTime startTimeUtc, DateTime endTimeUtc, ReservationStatus status)
    {
        StartTimeUtc = startTimeUtc;
        EndTimeUtc = endTimeUtc;
        Status = status;
    }
}
