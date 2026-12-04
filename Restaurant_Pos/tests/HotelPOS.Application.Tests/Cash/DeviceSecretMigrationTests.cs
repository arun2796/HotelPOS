using HotelPOS.Domain.Identity;
using HotelPOS.Infrastructure.Persistence;
using HotelPOS.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HotelPOS.Application.Tests.Cash;

// Final gap closure (SEC-001): Phase48_DeviceSecrets adds two NULLABLE columns, so terminals registered before it keep working. The test builds a
// database at the migration BEFORE Phase48, registers a terminal there (the state of every existing installation), applies the remaining migrations
// and checks the row survived untouched, is "not enrolled" (HasSecret false: transition mode lets it sign in, readiness lists it) and can be enrolled.
// Its own database, dropped afterwards.
public class DeviceSecretMigrationTests
{
    private const string BeforePhase48 = "20261203085127_Phase47_PerfRealtimeReports";

    [Fact]
    public async Task AnExistingDeviceRow_SurvivesPhase48_WithoutASecret_AndCanBeEnrolledAfterwards()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(TestPostgres.NewDatabase("devmig"), npgsql => npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options;
        await using var db = new AppDbContext(options);
        var id = Guid.NewGuid();
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(BeforePhase48);
            (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(m => m.EndsWith("Phase48_DeviceSecrets", StringComparison.Ordinal));

            await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO ""Devices"" (""Id"", ""Name"", ""Type"", ""IsActive"", ""RegisteredAt"", ""CreatedAt"")
                VALUES ({id}, 'LEGACY-POS-01', 2, TRUE, now(), now())");

            await migrator.MigrateAsync();

            (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
            var row = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == id);
            row.Name.Should().Be("LEGACY-POS-01");
            row.IsActive.Should().BeTrue();
            row.SecretHash.Should().BeNull("a terminal registered before Phase 12 has no secret");
            row.SecretIssuedAt.Should().BeNull();
            row.HasSecret.Should().BeFalse("it is not enrolled yet: transition mode lets it sign in and the readiness view lists it");

            var tracked = await db.Devices.SingleAsync(d => d.Id == id);
            tracked.SetSecretHash("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF", DateTime.UtcNow);
            await db.SaveChangesAsync();
            (await db.Devices.AsNoTracking().SingleAsync(d => d.Id == id)).HasSecret.Should().BeTrue();
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
