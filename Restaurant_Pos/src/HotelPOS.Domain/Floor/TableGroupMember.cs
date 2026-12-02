using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Floor;

// One table's membership of a table group (primary included). A table has at most one open row (LeftAtUtc null), enforced by a
// unique index, so it can be in only one group at a time and a group cannot form a cycle.
public sealed class TableGroupMember : BaseEntity
{
    private TableGroupMember()
    {
    }

    internal TableGroupMember(TableGroup group, Table table, bool isPrimary, DateTime joinedAtUtc)
    {
        Group = group;
        Table = table;
        TableId = table.Id;
        IsPrimary = isPrimary;
        JoinedAtUtc = joinedAtUtc;
    }

    public int TableGroupId { get; private set; }
    public TableGroup? Group { get; private set; }
    public int TableId { get; private set; }
    public Table? Table { get; private set; }
    public bool IsPrimary { get; private set; }
    public DateTime JoinedAtUtc { get; private set; }
    public DateTime? LeftAtUtc { get; private set; }

    public bool IsActive => LeftAtUtc is null;

    internal void Leave(DateTime nowUtc) => LeftAtUtc ??= nowUtc;
}
