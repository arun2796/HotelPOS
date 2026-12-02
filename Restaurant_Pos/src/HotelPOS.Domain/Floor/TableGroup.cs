using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Common;
using HotelPOS.Domain.Orders;

namespace HotelPOS.Domain.Floor;

// Tables joined for one party (MT1-MT9): ten guests on T01 (4 chairs) + T02 (6 chairs) are one visit, one order, one bill, and both
// tables stay physical tables of their own. The primary table carries the party's order. Every rule about who may join lives here;
// the old Table.Merge / Table.Join are gone. Table.MergedIntoTableId is kept in step for older readers.
public sealed class TableGroup : BaseEntity, IHasRowVersion
{
    private readonly List<TableGroupMember> _members = new();

    private TableGroup()
    {
    }

    public int PrimaryTableId { get; private set; }
    public Table? PrimaryTable { get; private set; }
    public int? PrimaryOrderId { get; private set; }
    public Order? PrimaryOrder { get; private set; }
    public TableGroupStatus Status { get; private set; }
    public DateTime OpenedAtUtc { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }
    public uint RowVersion { get; set; }

    public IReadOnlyCollection<TableGroupMember> Members => _members;

    public IEnumerable<TableGroupMember> ActiveMembers => _members.Where(m => m.LeftAtUtc is null);

    public IReadOnlyList<int> ActiveTableIds => ActiveMembers.Select(m => m.TableId).ToList();

    // The group starts with its primary table alone; Join adds the companions.
    public static TableGroup Open(Table primary, DateTime nowUtc)
    {
        if (!primary.IsActive || primary.Status is TableStatus.OutOfService or TableStatus.Cleaning)
        {
            throw new DomainException($"Table {primary.Code} is not available to lead a joined party.", ErrorCodes.TableNotAvailable);
        }

        if (primary.Status == TableStatus.Billing)
        {
            throw new DomainException($"Table {primary.Code} has asked for its bill, so no table can be added now.", ErrorCodes.InvalidStateTransition);
        }

        if (primary.Chairs.Any(c => c.Status == ChairStatus.PaidSeated))
        {
            throw new DomainException($"The party on table {primary.Code} has paid and is leaving, so no table can be added.", ErrorCodes.InvalidStateTransition);
        }

        if (primary.IsMerged || primary.MergedTables.Count > 0)
        {
            throw new DomainException($"Table {primary.Code} is already part of a joined group.", ErrorCodes.TableHasOtherGuests);
        }

        var group = new TableGroup
        {
            PrimaryTableId = primary.Id,
            PrimaryTable = primary,
            Status = TableGroupStatus.Active,
            OpenedAtUtc = nowUtc,
        };
        group._members.Add(new TableGroupMember(group, primary, isPrimary: true, nowUtc));
        return group;
    }

    // Adds a free table to the party. Returns false when the table is already a member (joining twice is a quiet no-op).
    // reservedSoon: the table has a booking starting inside the hold window; a manager may override it.
    public bool Join(Table table, DateTime nowUtc, bool reservedSoon = false, bool overrideReservation = false)
    {
        if (Status != TableGroupStatus.Active)
        {
            throw new DomainException("This group of tables is closed; start a new one.", ErrorCodes.InvalidStateTransition);
        }

        if (PrimaryOrder is { } order && !OrderStateMachine.IsActive(order.Status))
        {
            throw new DomainException("The party's order is already paid or closed, so no table can be added.", ErrorCodes.InvalidStateTransition);
        }

        if ((table.Id != 0 && table.Id == PrimaryTableId) || ReferenceEquals(table, PrimaryTable))
        {
            throw new DomainException("A table cannot be joined with itself.");
        }

        if (ActiveMembers.Any(m => ReferenceEquals(m.Table, table) || (table.Id != 0 && m.TableId == table.Id)))
        {
            return false;
        }

        if (!table.IsActive || table.Status is TableStatus.OutOfService or TableStatus.Cleaning)
        {
            throw new DomainException($"Table {table.Code} is out of service or being cleaned, so it cannot be joined.", ErrorCodes.TableNotAvailable);
        }

        if (table.Status == TableStatus.Billing)
        {
            throw new DomainException($"Table {table.Code} has asked for its bill, so it cannot be joined.", ErrorCodes.InvalidStateTransition);
        }

        if (table.CurrentOrderId is not null || table.CurrentOrder is not null)
        {
            throw new DomainException($"Table {table.Code} already has an order of its own. Combine the orders first, then join the table.", ErrorCodes.TableGroupHasSeparateOrder);
        }

        if (table.IsMerged || table.MergedTables.Count > 0 || table.Status != TableStatus.Available || table.HasOccupiedChairs)
        {
            throw new DomainException($"Table {table.Code} has other guests, so it cannot be joined.", ErrorCodes.TableHasOtherGuests);
        }

        if (reservedSoon && !overrideReservation)
        {
            throw new DomainException($"Table {table.Code} has a booking starting soon. A manager can override this.", ErrorCodes.TableReservedSoon);
        }

        var primary = PrimaryTable ?? throw new InvalidOperationException("The group primary table is not loaded.");
        table.EnterGroup(primary, nowUtc);
        _members.Add(new TableGroupMember(this, table, isPrimary: false, nowUtc));
        return true;
    }

    // Takes a companion table out again (a join made by mistake, or the table is not needed). Guests sitting on it must be moved
    // or released first (MT8): tableHasActiveChairs is what the caller found on the table chairs.
    public void Remove(Table table, bool tableHasActiveChairs, DateTime nowUtc)
    {
        var member = ActiveMembers.FirstOrDefault(m => ReferenceEquals(m.Table, table) || (table.Id != 0 && m.TableId == table.Id));
        if (member is null)
        {
            throw new DomainException($"Table {table.Code} is not part of this group.", ErrorCodes.InvalidStateTransition);
        }

        if (member.IsPrimary)
        {
            throw new DomainException($"Table {table.Code} leads the group. Close the group by finishing the party, or move it.", ErrorCodes.InvalidStateTransition);
        }

        if (tableHasActiveChairs)
        {
            throw new DomainException($"Guests are still seated on table {table.Code}. Move them to other chairs or release their chairs first.", ErrorCodes.InvalidStateTransition);
        }

        member.Leave(nowUtc);
        if (table.IsMerged)
        {
            table.Unmerge();
        }
    }

    // The party order. Orders live on the primary table; a second order of the group is never started (MT2).
    public void AttachOrder(Order order)
    {
        if (Status != TableGroupStatus.Active)
        {
            throw new DomainException("This group of tables is closed.", ErrorCodes.InvalidStateTransition);
        }

        if (order.TableId != PrimaryTableId && !ReferenceEquals(order.Table, PrimaryTable))
        {
            throw new DomainException("The group order belongs on its primary table.", ErrorCodes.ValidationError);
        }

        // A cancelled or paid order of the group may be replaced by the next one; an order still being served may not.
        if (PrimaryOrderId is { } existing && existing != order.Id && (PrimaryOrder is null || OrderStateMachine.IsActive(PrimaryOrder.Status)))
        {
            throw new DomainException("The group already has an order. Combine orders instead of opening another.", ErrorCodes.TableGroupHasSeparateOrder);
        }

        PrimaryOrder = order;
        if (order.Id != 0)
        {
            PrimaryOrderId = order.Id;
        }

        order.AttachToGroup(this);
    }

    // BD-03: the group ends when the party leaves; every member table is its own table again.
    public void Close(DateTime nowUtc)
    {
        if (Status == TableGroupStatus.Closed)
        {
            return;
        }

        Status = TableGroupStatus.Closed;
        ClosedAtUtc = nowUtc;
        foreach (var member in _members.Where(m => m.LeftAtUtc is null))
        {
            member.Leave(nowUtc);
            if (!member.IsPrimary && member.Table is { IsMerged: true } companion)
            {
                companion.Unmerge();
            }
        }
    }
}
