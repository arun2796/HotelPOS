using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Floor;

// A physical seat. Free -> Occupied -> (AwaitingBill) -> PaidSeated -> Cleaning -> Free: the guest who has paid still sits
// there until the group is marked departed (BD-01); a chair only becomes Free once nobody sits there and it is clean.
public sealed class Chair : BaseEntity, IHasRowVersion
{
    private Chair()
    {
    }

    public Chair(int tableId, int number)
    {
        if (number < 1)
        {
            throw new DomainException("Chair number must be 1 or greater.");
        }

        TableId = tableId;
        Number = number;
        Status = ChairStatus.Free;
        IsActive = true;
    }

    public int TableId { get; private set; }
    public Table? Table { get; private set; }
    public int Number { get; private set; }
    public ChairStatus Status { get; private set; }

    // False once the table lost this seat (capacity reduced) while its allocation history had to be kept (FLR-024).
    public bool IsActive { get; private set; } = true;
    public uint RowVersion { get; set; }

    // Somebody is (or just was) sitting here: it blocks the table's capacity, deactivation and every new allocation.
    public bool IsInUse => Status is ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated;

    public void Occupy()
    {
        if (Status == ChairStatus.Occupied)
        {
            return;
        }

        if (Status is not (ChairStatus.Free or ChairStatus.Reserved))
        {
            throw new DomainException($"Chair {Number} is not available ({Status}).", ErrorCodes.ConcurrencyConflict);
        }

        Status = ChairStatus.Occupied;
    }

    public void MarkAwaitingBill()
    {
        if (Status != ChairStatus.Occupied && Status != ChairStatus.AwaitingBill)
        {
            throw new DomainException($"Chair {Number} is {Status} and cannot await billing.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.AwaitingBill;
    }

    // The requested bill was reopened for changes: the group is ordering again.
    public void ReturnToOccupied()
    {
        if (Status == ChairStatus.Occupied)
        {
            return;
        }

        if (Status != ChairStatus.AwaitingBill)
        {
            throw new DomainException($"Chair {Number} is {Status}, not waiting for the bill.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.Occupied;
    }

    // The party that paid orders more (a supplemental order): the guest never left, so the chair is theirs again.
    public void ResumeOrdering()
    {
        if (Status is ChairStatus.Occupied)
        {
            return;
        }

        if (Status != ChairStatus.PaidSeated)
        {
            throw new DomainException($"Chair {Number} is {Status}, not a paid seat the guest is still sitting at.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.Occupied;
    }

    // The bill is paid but the guest has not left: the chair stays blocked until the group departs.
    public void MarkPaidSeated()
    {
        if (Status is not (ChairStatus.Occupied or ChairStatus.AwaitingBill or ChairStatus.PaidSeated))
        {
            throw new DomainException($"Chair {Number} is {Status} and cannot be marked paid-seated.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.PaidSeated;
    }

    // The guest has left and the seat is being wiped; a chair with a live order cannot be cleaned.
    public void MarkCleaning()
    {
        if (Status is ChairStatus.Occupied or ChairStatus.AwaitingBill)
        {
            throw new DomainException($"Chair {Number} has an active order.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.Cleaning;
    }

    public void MarkClean()
    {
        if (Status != ChairStatus.Cleaning)
        {
            throw new DomainException($"Chair {Number} is {Status}, not being cleaned.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.Free;
    }

    public void Reserve()
    {
        if (IsInUse)
        {
            throw new DomainException($"Chair {Number} is occupied and cannot be reserved.", ErrorCodes.ConcurrencyConflict);
        }

        Status = ChairStatus.Reserved;
    }

    public void Release() => Status = ChairStatus.Free;

    // The table lost this seat (capacity reduced): it stays in the database so allocations that ever pointed at it keep their history (FLR-024).
    public void Deactivate()
    {
        if (IsInUse)
        {
            throw new DomainException($"Chair {Number} is in use ({Status}) and cannot be removed from the table.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.Free;
        IsActive = false;
    }

    public void Reactivate() => IsActive = true;
}
