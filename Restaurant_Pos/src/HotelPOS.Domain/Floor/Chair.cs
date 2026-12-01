using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Floor;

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
    }

    public int TableId { get; private set; }
    public Table? Table { get; private set; }
    public int Number { get; private set; }
    public ChairStatus Status { get; private set; }
    public uint RowVersion { get; set; }

    public bool IsInUse => Status is ChairStatus.Occupied or ChairStatus.AwaitingBill;

    public void Occupy()
    {
        if (Status == ChairStatus.Occupied)
        {
            return;
        }

        if (Status is not (ChairStatus.Free or ChairStatus.Reserved or ChairStatus.Cleaning))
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

    public void MarkCleaning()
    {
        if (IsInUse)
        {
            throw new DomainException($"Chair {Number} has an active order.", ErrorCodes.InvalidStateTransition);
        }

        Status = ChairStatus.Cleaning;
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
}
