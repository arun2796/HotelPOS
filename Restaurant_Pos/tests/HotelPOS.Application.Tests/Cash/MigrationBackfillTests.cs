using HotelPOS.Application.Features.Billing.Commands;
using HotelPOS.Application.Features.Shifts.Commands;
using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace HotelPOS.Application.Tests.Cash;

// Phase 19: migrations Phase43, Phase47, Phase48 and Phase49 are applied by the fixture (MigrateAsync on an empty database) for the first time;
// these tests also prove the model matches them and that the Phase43 backfill statements do what they promise on real rows (the empty-database
// run only syntax-checks them).
public class MigrationBackfillTests : CashTestBase
{
    private static readonly string[] Expected =
    {
        "_Phase43_Phases7to11", "_Phase47_PerfRealtimeReports", "_Phase48_DeviceSecrets", "_Phase49_CodeGaps",
    };

    public MigrationBackfillTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    protected override bool OpensCounterShifts => true;

    [Fact]
    public async Task ThePhase43To49Migrations_AreApplied_AndTheModelHasNothingPending()
    {
        var applied = await QueryAsync(db => db.Database.GetAppliedMigrationsAsync());
        foreach (var suffix in Expected)
        {
            applied.Should().Contain(m => m.EndsWith(suffix, StringComparison.Ordinal));
        }

        (await QueryAsync(db => db.Database.GetPendingMigrationsAsync())).Should().BeEmpty();
        await QueryAsync(db =>
        {
            db.Database.HasPendingModelChanges().Should().BeFalse("the snapshot and the model agree: no migration is missing");
            return Task.FromResult(0);
        });
    }

    [Theory]
    [InlineData("Payments", "VerificationStatus")]
    [InlineData("Payments", "ExternalTxnId")]
    [InlineData("Payments", "IsReversal")]
    [InlineData("BillItems", "ItemDiscountApprovedBy")]
    [InlineData("BillItems", "HsnSac")]
    [InlineData("Categories", "ParentId")]
    [InlineData("PreparationStations", "PickupReminderMinutes")]
    [InlineData("Devices", "SecretHash")]
    [InlineData("Devices", "SecretIssuedAt")]
    [InlineData("KitchenOrders", "WaiterNameAtCreate")]
    [InlineData("CashShifts", "ClosingSnapshotJson")]
    [InlineData("PrintLogs", "ReprintReason")]
    public async Task TheColumnsOfTheNewMigrations_ExistInTheDatabase(string table, string column)
    {
        var count = await QueryAsync(async db =>
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            await db.Database.OpenConnectionAsync();
            command.CommandText = "SELECT count(*) FROM information_schema.columns WHERE table_name = @t AND column_name = @c";
            foreach (var (name, value) in new[] { ("t", table), ("c", column) })
            {
                var p = command.CreateParameter();
                p.ParameterName = name;
                p.Value = value;
                command.Parameters.Add(p);
            }

            return Convert.ToInt32(await command.ExecuteScalarAsync());
        });

        count.Should().Be(1);
    }

    // The statements of Phase43's Up that change existing rows, as the migration itself holds them.
    private static string BackfillContaining(string fragment) =>
        BackfillStatements().Single(s => s.Contains(fragment, StringComparison.Ordinal));

    private static IReadOnlyList<string> BackfillStatements()
    {
        var type = typeof(AppDbContext).Assembly.GetType("HotelPOS.Infrastructure.Persistence.Migrations.Phase43_Phases7to11", throwOnError: true)!;
        var migration = (Migration)Activator.CreateInstance(type)!;
        return migration.UpOperations.OfType<SqlOperation>().Select(o => o.Sql).ToList();
    }

    private Task RunAsync(string sql) => QueryAsync(db => db.Database.ExecuteSqlRawAsync(sql));

    [Fact]
    public async Task TheShiftVarianceBackfill_WritesOneAdjustmentPerClosedShiftWithAVariance_AndCanRunTwice()
    {
        var v = await VenueAsync();
        var shift = await OpenShiftAsync(CounterA, v.CashierA, "cashierA", Roles.Cashier, await NotesAsync(500m, 2));
        AsCashierA(v);
        (await SendAsync(new CloseShiftCommand(shift.Id, new CloseShiftRequest
        {
            Counts = new[] { await NotesAsync(500m, 1), await NotesAsync(200m, 2), await NotesAsync(50m, 1) }, VarianceReason = "Short by fifty", RowVersion = shift.RowVersion,
        }))).IsSuccess.Should().BeTrue();
        await QueryAsync(db => db.CashAdjustments.ExecuteDeleteAsync());

        var sql = BackfillContaining("INSERT INTO \"CashAdjustments\"");
        await RunAsync(sql);
        await RunAsync(sql);

        var rows = await QueryAsync(db => db.CashAdjustments.Select(a => new { a.ShiftId, a.Amount, a.Reason }).ToListAsync());
        rows.Should().ContainSingle().Which.Should().BeEquivalentTo(new { ShiftId = shift.Id, Amount = -50m, Reason = "Short by fifty" });
    }

    [Fact]
    public async Task TheAvailabilityBackfill_MarksHandSwitchedOffDishes_ButNotOnesThatSoldOut()
    {
        var v = await VenueAsync();
        var sql = BackfillContaining("\"ManuallyUnavailable\"");

        await QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"MenuItems\" SET \"IsAvailable\" = false, \"ManuallyUnavailable\" = false, \"StockMode\" = 0 WHERE \"Id\" = {v.Biryani}"));
        await RunAsync(sql);
        (await QueryAsync(db => db.MenuItems.Where(i => i.Id == v.Biryani).Select(i => i.ManuallyUnavailable).SingleAsync())).Should().BeTrue("not counted and off = somebody switched it off");

        await QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"MenuItems\" SET \"IsAvailable\" = false, \"ManuallyUnavailable\" = false, \"StockMode\" = 1, \"StockRemaining\" = 0 WHERE \"Id\" = {v.Biryani}"));
        await RunAsync(sql);
        (await QueryAsync(db => db.MenuItems.Where(i => i.Id == v.Biryani).Select(i => i.ManuallyUnavailable).SingleAsync())).Should().BeFalse("counted and at zero = it ran out");
    }

    [Fact]
    public async Task TheBillHsnAndTicketHeaderBackfills_FillOldRowsFromTheLiveData()
    {
        var v = await VenueAsync();
        var bill = await BillAsync(v, v.Tables[0], quantity: 1);
        await QueryAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"MenuItems\" SET \"HsnSac\" = '210690' WHERE \"Id\" = {v.Biryani}"));
        await QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE \"BillItems\" SET \"HsnSac\" = NULL");
            return await db.Database.ExecuteSqlRawAsync("UPDATE \"KitchenOrders\" SET \"WaiterNameAtCreate\" = NULL, \"TableLabelAtCreate\" = NULL");
        });

        await RunAsync(BackfillContaining("UPDATE \"BillItems\" bi"));
        await RunAsync(BackfillContaining("\"WaiterNameAtCreate\" = u.\"DisplayName\""));
        await RunAsync(BackfillContaining("\"TableLabelAtCreate\" = t.\"Code\""));

        (await QueryAsync(db => db.BillItems.Where(b => b.BillId == bill.Id).Select(b => b.HsnSac).SingleAsync())).Should().Be("210690");
        var ticket = await QueryAsync(db => db.KitchenOrders.Where(k => k.OrderId == bill.OrderId).SingleAsync());
        (ticket.WaiterNameAtCreate, ticket.TableLabelAtCreate).Should().Be(("waiter1", "T01"));
    }
}
