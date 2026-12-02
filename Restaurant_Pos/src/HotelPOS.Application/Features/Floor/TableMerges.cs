using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Enums;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Application.Features.Floor;

// A group of joined tables ends with the party: when the primary table becomes free again its companion tables are freed with it
// (BD-03). Kept under its old name because every settle, cancel, void and depart path already calls it.
internal sealed class TableMerges
{
    private readonly IAfterCommit _afterCommit;
    private readonly TableEvents _events;
    private readonly TableGroups _groups;

    public TableMerges(IAfterCommit afterCommit, TableEvents events, TableGroups groups)
    {
        _afterCommit = afterCommit;
        _events = events;
        _groups = groups;
    }

    // Call right after the primary table was detached from / released from its order, before saving. A primary that
    // still has seated guests (a cancelled order on an already-seated table) keeps its group.
    public async Task ReleaseCompanionsAsync(Table? primary, CancellationToken cancellationToken)
    {
        if (primary is null || primary.Status != TableStatus.Available)
        {
            return;
        }

        var closed = await _groups.CloseAsync(primary, cancellationToken);
        foreach (var companion in closed.Freed)
        {
            var table = companion;
            _afterCommit.Enqueue(() => _events.PublishStatusAsync(table));
        }

        if (closed.Snapshot is { } snapshot)
        {
            _afterCommit.Enqueue(() => _events.PublishGroupChangedAsync(snapshot, active: false));
        }
    }
}
