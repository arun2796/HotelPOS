using HotelPOS.Application.Common;
using HotelPOS.Contracts.Floor;
using HotelPOS.Contracts.Reservations;
using HotelPOS.Domain.Floor;

namespace HotelPOS.Application.Features.Floor;

internal static class TableMapping
{
    public static TableDto ToDto(Table table, ReservationSummaryDto? upcomingReservation = null) =>
        ToDto(table, table.Section?.Name ?? string.Empty, upcomingReservation);

    public static TableDto ToDto(
        Table table,
        string sectionName,
        ReservationSummaryDto? upcomingReservation = null,
        decimal? orderTotal = null,
        IReadOnlyList<ChairDto>? chairs = null,
        decimal? runningBillTotal = null,
        IReadOnlyList<BillLetterDto>? billLetters = null) => new()
    {
        Id = table.Id,
        Code = table.Code,
        Name = table.Name,
        SectionId = table.SectionId,
        SectionName = sectionName,
        Capacity = table.Capacity,
        SortOrder = table.SortOrder,
        Status = table.Status,
        GuestCount = table.GuestCount,
        OccupiedAtUtc = table.OccupiedAt,
        OccupancyStamp = table.OccupiedAt is { } occupiedAt ? $"o{occupiedAt.Ticks:x}" : $"f{(table.UpdatedAt ?? table.CreatedAt).Ticks:x}",
        IsActive = table.IsActive,
        CurrentOrderId = table.CurrentOrderId,
        CurrentOrderNumber = table.CurrentOrder?.OrderNumber,
        CurrentOrderTotal = orderTotal,
        MergedIntoTableId = table.MergedIntoTableId,
        MergedIntoTableCode = table.MergedInto?.Code,
        MergedTableCodes = table.MergedTables.Select(t => t.Code).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
        MergedTableIds = table.MergedTables.OrderBy(t => t.Code, StringComparer.OrdinalIgnoreCase).Select(t => t.Id).ToList(),
        SeatCodes = TableSeats.CodesFor(table.Code, table.Capacity),
        UpcomingReservation = upcomingReservation,
        PosX = table.PosX,
        PosY = table.PosY,
        Width = table.Width,
        Height = table.Height,
        Shape = table.Shape,
        Rotation = table.Rotation,
        Chairs = chairs ?? table.Chairs.Where(c => c.IsActive).OrderBy(c => c.Number).Select(c => new ChairDto
        {
            Id = c.Id,
            TableId = c.TableId,
            TableCode = table.Code,
            Number = c.Number,
            Status = c.Status,
            RowVersion = RowVersions.Encode(c.RowVersion),
        }).ToList(),
        BillLetters = billLetters ?? BillLetterHelper.LettersForCapacity(table.Capacity)
            .Select(l => new BillLetterDto { Letter = l, State = BillLetterState.Free })
            .ToList(),
        RunningBillTotal = runningBillTotal ?? orderTotal,
        RowVersion = RowVersions.Encode(table.RowVersion),
    };
}
