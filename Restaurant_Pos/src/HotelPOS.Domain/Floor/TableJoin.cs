using HotelPOS.Contracts.Common;
using HotelPOS.Domain.Common;

namespace HotelPOS.Domain.Floor;

public sealed class TableJoin : BaseEntity
{
    private TableJoin()
    {
    }

    public TableJoin(int primaryTableId, int? parentOrderId, IEnumerable<int> tableIds, DateTime nowUtc)
    {
        var ids = tableIds.Distinct().OrderBy(id => id).ToList();
        if (ids.Count < 2 || !ids.Contains(primaryTableId))
        {
            throw new DomainException("At least two tables including the primary table are required to join.", ErrorCodes.ValidationError);
        }

        PrimaryTableId = primaryTableId;
        ParentOrderId = parentOrderId;
        TableIdsCsv = string.Join(",", ids);
        IsActive = true;
        JoinedAtUtc = nowUtc;
    }

    public int PrimaryTableId { get; private set; }
    public int? ParentOrderId { get; private set; }
    public string TableIdsCsv { get; private set; } = string.Empty;
    public bool IsActive { get; private set; }
    public DateTime JoinedAtUtc { get; private set; }
    public DateTime? UnjoinedAtUtc { get; private set; }

    public IReadOnlyList<int> GetTableIds() =>
        string.IsNullOrWhiteSpace(TableIdsCsv)
            ? Array.Empty<int>()
            : TableIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(int.Parse)
                .ToList();

    public void SetParentOrder(int orderId) => ParentOrderId = orderId;

    public void Unjoin(DateTime nowUtc)
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        UnjoinedAtUtc = nowUtc;
    }
}
