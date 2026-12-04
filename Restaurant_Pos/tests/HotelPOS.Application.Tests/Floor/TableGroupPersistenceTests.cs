using HotelPOS.Application.Tests.Support;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Floor;
using HotelPOS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HotelPOS.Application.Tests.Floor;

// Phase 5 Task 1 (FLR-014, FLR-015 base): a table has at most one open membership, so two terminals joining the same table into
// different groups cannot both win, and no group can contain another group's primary. Also the backfill of old merges.
public class TableGroupPersistenceTests : FloorGroupTestBase
{
    public TableGroupPersistenceTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    private static Task<Table> LoadAsync(AppDbContext db, int id) => db.Tables.Include(t => t.Chairs).Include(t => t.MergedTables).SingleAsync(t => t.Id == id);

    [Fact]
    public async Task ConcurrentJoinOfTheSameTableIntoTwoGroups_OneWins_TheOtherIsStopped()
    {
        var v = await VenueAsync(3);
        var (t1, t2, t3) = (v.Tables[0], v.Tables[1], v.Tables[2]);

        // Two terminals each read T03 as free, in their own context.
        await using var scopeA = Fixture.Services.CreateAsyncScope();
        await using var scopeB = Fixture.Services.CreateAsyncScope();
        var dbA = scopeA.ServiceProvider.GetRequiredService<AppDbContext>();
        var dbB = scopeB.ServiceProvider.GetRequiredService<AppDbContext>();
        var groupA = TableGroup.Open(await LoadAsync(dbA, t1), Clock.UtcNow);
        groupA.Join(await LoadAsync(dbA, t3), Clock.UtcNow);
        var groupB = TableGroup.Open(await LoadAsync(dbB, t2), Clock.UtcNow);
        groupB.Join(await LoadAsync(dbB, t3), Clock.UtcNow);
        dbA.TableGroups.Add(groupA);
        dbB.TableGroups.Add(groupB);

        await dbA.SaveChangesAsync();
        var loser = async () => await dbB.SaveChangesAsync();

        await loser.Should().ThrowAsync<DbUpdateException>("the second terminal lost the race for T03");
        var open = await QueryAsync(db => db.TableGroupMembers.AsNoTracking().Where(m => m.TableId == t3 && m.LeftAtUtc == null).ToListAsync());
        open.Should().ContainSingle("T03 is in exactly one group");
        open.Single().TableGroupId.Should().Be(groupA.Id);
    }

    [Fact]
    public async Task TheDatabaseRefusesASecondOpenMembership_AndAcceptsOneOnceTheFirstLeft()
    {
        var v = await VenueAsync(3);
        await using var scope = Fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var group = TableGroup.Open(await LoadAsync(db, v.Tables[0]), Clock.UtcNow);
        group.Join(await LoadAsync(db, v.Tables[1]), Clock.UtcNow);
        db.TableGroups.Add(group);
        await db.SaveChangesAsync();
        var tableId = v.Tables[1];

        var insert = $"INSERT INTO \"TableGroupMembers\" (\"TableGroupId\", \"TableId\", \"IsPrimary\", \"JoinedAtUtc\", \"CreatedAt\") VALUES ({group.Id}, {tableId}, FALSE, now(), now())";
        var again = async () => await db.Database.ExecuteSqlRawAsync(insert);
        (await again.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("IX_TableGroupMembers_TableId_Active");

        await db.Database.ExecuteSqlRawAsync($"UPDATE \"TableGroupMembers\" SET \"LeftAtUtc\" = now() WHERE \"TableId\" = {tableId}");
        await db.Database.ExecuteSqlRawAsync(insert);
        (await db.TableGroupMembers.CountAsync(m => m.TableId == tableId)).Should().Be(2, "history stays, only one row is open");
    }

    [Fact]
    public async Task AGroupKeepsItsSharedOrder_AndTheOrderPointsBack()
    {
        var v = await VenueAsync(2);
        CurrentUser.SignIn(v.Waiter, "waiter1", Roles.Waiter);
        var order = await GroupAsync(v, v.Tables[0], new[] { 1 }, guests: 1, submit: false);

        await using var scope = Fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var primary = await LoadAsync(db, v.Tables[0]);
        var group = TableGroup.Open(primary, Clock.UtcNow);
        var tracked = await db.Orders.SingleAsync(o => o.Id == order.Id);
        group.AttachOrder(tracked);
        db.TableGroups.Add(group);
        await db.SaveChangesAsync();

        var saved = await QueryAsync(d => d.TableGroups.AsNoTracking().SingleAsync());
        saved.PrimaryOrderId.Should().Be(order.Id);
        saved.Status.Should().Be(TableGroupStatus.Active);
        (await QueryAsync(d => d.Orders.AsNoTracking().Where(o => o.Id == order.Id).Select(o => o.TableGroupId).SingleAsync())).Should().Be(group.Id);
    }

    [Fact]
    public async Task Backfill_TurnsOldMergesIntoGroups_AndListsWhatItCannotResolve()
    {
        var v = await VenueAsync(8);
        var t = v.Tables;

        // The party on T01 (one order) with T02 and T03 merged in, and an active old-style join row for it.
        var one = await GroupAsync(v, t[0], new[] { 1 }, guests: 1, submit: false);
        // T05 has two groups (bill letters A and B) and one companion: the shared order cannot be told.
        await GroupAsync(v, t[4], new[] { 1 }, guests: 1, submit: false);
        await GroupAsync(v, t[4], new[] { 2 }, guests: 1, submit: false);
        // A stale join row of a primary that no longer has companions.
        await QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                $"UPDATE \"Tables\" SET \"MergedIntoTableId\" = {t[0]}, \"Status\" = {(int)TableStatus.Occupied} WHERE \"Id\" IN ({t[1]}, {t[2]})");
            await db.Database.ExecuteSqlRawAsync(
                $"UPDATE \"Tables\" SET \"MergedIntoTableId\" = {t[4]}, \"Status\" = {(int)TableStatus.Occupied} WHERE \"Id\" = {t[5]}");
            await db.Database.ExecuteSqlRawAsync(
                $"INSERT INTO \"TableJoins\" (\"PrimaryTableId\", \"ParentOrderId\", \"TableIdsCsv\", \"IsActive\", \"JoinedAtUtc\", \"CreatedAt\") VALUES ({t[0]}, {one.Id}, '{t[0]},{t[1]},{t[2]}', TRUE, now() - interval '1 hour', now()), ({t[6]}, NULL, '{t[6]},{t[7]}', TRUE, now(), now())");
            return 0;
        });

        // Run the migration backfill, twice: it must be safe to repeat.
        await QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(TableGroupBackfill.Sql);
            await db.Database.ExecuteSqlRawAsync(TableGroupBackfill.Sql);
            return 0;
        });

        var groups = await QueryAsync(db => db.TableGroups.AsNoTracking().Include(g => g.Members).OrderBy(g => g.PrimaryTableId).ToListAsync());
        groups.Should().HaveCount(2, "one group per primary table, however often the backfill runs");
        var party = groups.Single(g => g.PrimaryTableId == t[0]);
        party.Status.Should().Be(TableGroupStatus.Active);
        party.Members.Where(m => m.LeftAtUtc == null).Select(m => m.TableId).Should().BeEquivalentTo(new[] { t[0], t[1], t[2] });
        party.Members.Single(m => m.TableId == t[0]).IsPrimary.Should().BeTrue();
        party.PrimaryOrderId.Should().Be(one.Id);
        (await QueryAsync(db => db.Orders.AsNoTracking().Where(o => o.Id == one.Id).Select(o => o.TableGroupId).SingleAsync())).Should().Be(party.Id);

        var ambiguous = groups.Single(g => g.PrimaryTableId == t[4]);
        ambiguous.PrimaryOrderId.Should().BeNull("two active orders: the shared order is not guessed");
        (await QueryAsync(db => db.TableJoins.AsNoTracking().Where(j => j.PrimaryTableId == t[6]).Select(j => j.IsActive).SingleAsync())).Should().BeFalse("a join row with no merged companions is stale");

        var unresolved = await QueryAsync(async db =>
        {
            var rows = new List<string>();
            await using var connection = db.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = TableGroupBackfill.UnresolvedSql;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add($"{reader.GetString(0)}\t{reader.GetInt32(1)}\t{reader.GetString(2)}");
            }

            return rows;
        });
        unresolved.Should().ContainSingle(r => r.StartsWith("MULTIPLE_ACTIVE_ORDERS\t" + t[4]));
        WriteEvidence(unresolved);
    }

    // The unresolved rows go to evidence/p05-backfill-unresolved.txt (Phase 21 reads it again on a copy of a real database).
    private static void WriteEvidence(IReadOnlyList<string> rows)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var evidence = Path.Combine(dir.FullName, ".chatgpt", "enterprise-pos-final", "evidence");
            if (Directory.Exists(evidence))
            {
                File.WriteAllLines(Path.Combine(evidence, "p05-backfill-unresolved.txt"),
                    new[] { "# Rows the Phase41_TableGroups backfill could not resolve (test database, seeded legacy data). Columns: reason, table id, detail." }.Concat(rows));
                return;
            }
        }
    }
}
