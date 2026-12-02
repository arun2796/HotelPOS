using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Floor;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Orders;
using HotelPOS.Desktop.Services.Ui;
using NSubstitute;

namespace HotelPOS.Desktop.Tests.Tables;

// Phase 5 (MT3, MT4): the details of a joined table list the chairs of every table of the party, named by table (T02-C1).
public sealed class JoinedTableChairsTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    private static ChairDto Chair(string table, int tableId, int number, ChairStatus status = ChairStatus.Free, string? letter = null) =>
        new() { Id = tableId * 100 + number, TableId = tableId, TableCode = table, Number = number, Status = status, BillLetter = letter };

    private static TableTileViewModel Primary(bool joined) => new(new TableDto
    {
        Id = 1, Code = "T01", SectionId = 1, SectionName = "Hall", Capacity = 2, Status = TableStatus.Occupied, IsActive = true, GuestCount = 3, RowVersion = "v1",
        MergedTableCodes = joined ? new[] { "T02" } : Array.Empty<string>(), MergedTableIds = joined ? new[] { 2 } : Array.Empty<int>(),
        Chairs = new[] { Chair("T01", 1, 1, ChairStatus.Occupied, "A"), Chair("T01", 1, 2) },
    }, Now);

    private static TableTileViewModel Companion() => new(new TableDto
    {
        Id = 2, Code = "T02", SectionId = 1, SectionName = "Hall", Capacity = 3, Status = TableStatus.Occupied, IsActive = true, RowVersion = "v2",
        MergedIntoTableId = 1, MergedIntoTableCode = "T01",
        Chairs = new[] { Chair("T02", 2, 1, ChairStatus.Occupied, "A"), Chair("T02", 2, 2), Chair("T02", 2, 3) },
    }, Now);

    private static TableDetailsViewModel Details(TableTileViewModel tile, params TableTileViewModel[] all)
    {
        var vm = new TableDetailsViewModel(Substitute.For<IFloorApi>(), Substitute.For<IOrdersApi>(), Substitute.For<ILocalDraftStore>(), Substitute.For<INavigationService>(),
            Substitute.For<IDialogService>(), Substitute.For<INotificationService>(), _ => { }, () => Task.CompletedTask, canTakeOrders: true, mergeCandidates: () => all);
        vm.Show(tile);
        return vm;
    }

    [Fact]
    public void ChairChips_JoinedGroup_ListEveryTablesChairsWithQualifiedLabels()
    {
        var primary = Primary(joined: true);
        var vm = Details(primary, primary, Companion());

        vm.ChairChips.Select(c => c.Label).Should().Equal("T01-C1", "T01-C2", "T02-C1", "T02-C2", "T02-C3");
        vm.ChairChips.Single(c => c.Label == "T02-C1").StatusText.Should().Be("Occupied");
        vm.ChairChips.Single(c => c.Label == "T02-C1").Caption.Should().Be("T02-C1 · Bill A");
    }

    [Fact]
    public void ChairChips_SingleTable_KeepsThePlainNumbers()
    {
        var primary = Primary(joined: false);
        var vm = Details(primary, primary, Companion());

        vm.ChairChips.Select(c => c.Label).Should().Equal("C1", "C2");
    }
    // MT3: both tiles carry the link badge; a table on its own has none.
    [Fact]
    public void Tile_OfJoinedTables_CarriesTheLinkBadge_OnEveryMember()
    {
        var shared = new[] { "T01", "T02" };
        var primary = new TableTileViewModel(new TableDto
        {
            Id = 1, Code = "T01", SectionId = 1, SectionName = "Hall", Capacity = 4, Status = TableStatus.Occupied, IsActive = true, RowVersion = "v1",
            MergedTableCodes = new[] { "T02" }, TableGroupId = 3, IsGroupPrimary = true, GroupOrderNumber = 1001, GroupTableCodes = shared,
        }, Now);
        var companion = new TableTileViewModel(new TableDto
        {
            Id = 2, Code = "T02", SectionId = 1, SectionName = "Hall", Capacity = 6, Status = TableStatus.Occupied, IsActive = true, RowVersion = "v2",
            MergedIntoTableId = 1, MergedIntoTableCode = "T01", TableGroupId = 3, GroupOrderNumber = 1001, GroupTableCodes = shared,
        }, Now);

        primary.JoinBadge.Should().Be("G3 · #1001 · with T02");
        companion.JoinBadge.Should().Be("G3 · #1001 · with T01");
        Primary(joined: false).JoinBadge.Should().BeEmpty();
    }
}
