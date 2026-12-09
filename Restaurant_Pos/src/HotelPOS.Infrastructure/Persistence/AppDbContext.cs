using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Domain.Administration;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Cash;
using HotelPOS.Domain.Customers;
using HotelPOS.Domain.Finance;
using HotelPOS.Domain.Licensing;
using HotelPOS.Domain.Gst;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Identity;
using HotelPOS.Domain.Menu;
using HotelPOS.Domain.Orders;
using HotelPOS.Domain.Printing;
using HotelPOS.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HotelPOS.Infrastructure.Persistence;

public sealed class AppDbContext : DbContext, IAppDbContext, ISettingSnapshot
{
    // One copy of the settings table per context (= per request or background iteration); see ISettingSnapshot.
    private Dictionary<string, string>? _settingSnapshot;

    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Backup> Backups => Set<Backup>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<PreparationStation> PreparationStations => Set<PreparationStation>();
    public DbSet<PaymentMethod> PaymentMethods => Set<PaymentMethod>();
    public DbSet<Section> Sections => Set<Section>();
    public DbSet<Table> Tables => Set<Table>();
    public DbSet<Chair> Chairs => Set<Chair>();
    public DbSet<TableJoin> TableJoins => Set<TableJoin>();
    public DbSet<TableGroup> TableGroups => Set<TableGroup>();
    public DbSet<TableGroupMember> TableGroupMembers => Set<TableGroupMember>();
    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<ReservationChair> ReservationChairs => Set<ReservationChair>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Tax> Taxes => Set<Tax>();
    public DbSet<ModifierGroup> ModifierGroups => Set<ModifierGroup>();
    public DbSet<ModifierOption> ModifierOptions => Set<ModifierOption>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<MenuItemPortion> MenuItemPortions => Set<MenuItemPortion>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<MenuItemModifierGroup> MenuItemModifierGroups => Set<MenuItemModifierGroup>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderChair> OrderChairs => Set<OrderChair>();
    public DbSet<OrderBatchKey> OrderBatchKeys => Set<OrderBatchKey>();
    public DbSet<OrderConsolidation> OrderConsolidations => Set<OrderConsolidation>();
    public DbSet<KitchenOrder> KitchenOrders => Set<KitchenOrder>();
    public DbSet<KitchenVoidTicket> KitchenVoidTickets => Set<KitchenVoidTicket>();
    public DbSet<KitchenOrderAmendment> KitchenOrderAmendments => Set<KitchenOrderAmendment>();
    public DbSet<KitchenOrderItem> KitchenOrderItems => Set<KitchenOrderItem>();
    public DbSet<Discount> Discounts => Set<Discount>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<BillItem> BillItems => Set<BillItem>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<InvoiceCounter> InvoiceCounters => Set<InvoiceCounter>();
    public DbSet<DocumentTemplate> DocumentTemplates => Set<DocumentTemplate>();
    public DbSet<PrintLogEntry> PrintLogs => Set<PrintLogEntry>();
    public DbSet<Denomination> Denominations => Set<Denomination>();
    public DbSet<CashShift> CashShifts => Set<CashShift>();
    public DbSet<CashShiftCount> CashShiftCounts => Set<CashShiftCount>();
    public DbSet<CashMovement> CashMovements => Set<CashMovement>();
    public DbSet<CashShiftRevision> CashShiftRevisions => Set<CashShiftRevision>();
    public DbSet<CashAdjustment> CashAdjustments => Set<CashAdjustment>();
    public DbSet<CashShiftMethodCount> CashShiftMethodCounts => Set<CashShiftMethodCount>();
    public DbSet<NonTillCollection> NonTillCollections => Set<NonTillCollection>();
    public DbSet<BusinessDayClose> BusinessDayCloses => Set<BusinessDayClose>();
    public DbSet<PeriodClose> PeriodCloses => Set<PeriodClose>();
    public DbSet<ServerLicense> ServerLicenses => Set<ServerLicense>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ImportEntry> ImportEntries => Set<ImportEntry>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();

    // Seating serialiser (Phase 4, TC5): takes the table row lock for the rest of the command's transaction, so two groups
    // choosing chairs on one table are seated one after the other, each reading what the other committed, instead of both
    // writing the table row and one failing on its row version. Take it before the table or its chairs are first read.
    public async Task LockTableAsync(int tableId, CancellationToken cancellationToken = default) =>
        await Database.SqlQuery<int>($"SELECT \"Id\" AS \"Value\" FROM \"Tables\" WHERE \"Id\" = {tableId} FOR UPDATE").ToListAsync(cancellationToken);

    public async Task LockBillAsync(int billId, CancellationToken cancellationToken = default) =>
        await Database.SqlQuery<int>($"SELECT \"Id\" AS \"Value\" FROM \"Bills\" WHERE \"Id\" = {billId} FOR UPDATE").ToListAsync(cancellationToken);

    // Table before order, the order the seating commands take them in (LockTableAsync, then the order row is written): a payment or a
    // kitchen tap on a dine-in order never holds the order while waiting for its table when a chair change holds the table and waits for the order.
    public async Task LockOrderAsync(int orderId, CancellationToken cancellationToken = default)
    {
        if (Database.CurrentTransaction is null)
        {
            return;
        }

        if (await Orders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.TableId).FirstOrDefaultAsync(cancellationToken) is { } tableId)
        {
            await LockTableAsync(tableId, cancellationToken);
        }

        await Database.SqlQuery<int>($"SELECT \"Id\" AS \"Value\" FROM \"Orders\" WHERE \"Id\" = {orderId} FOR UPDATE").ToListAsync(cancellationToken);
    }

    public async Task<StockTake?> TakeStockAsync(int menuItemId, int quantity, CancellationToken cancellationToken = default)
    {
        var connection = Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await Database.OpenConnectionAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            WITH old AS (SELECT "Id", "StockRemaining" AS "Prev" FROM "MenuItems" WHERE "Id" = @id FOR UPDATE)
            UPDATE "MenuItems" AS m
            SET "StockRemaining" = GREATEST(0, old."Prev" - @q),
                "IsAvailable" = old."Prev" - @q > 0
            FROM old
            WHERE m."Id" = old."Id" AND m."IsAvailable" AND old."Prev" IS NOT NULL
              AND ((m."StockMode" = 1 AND old."Prev" >= @q) OR m."StockMode" = 2)
            RETURNING old."Prev", m."StockRemaining"
            """;
        foreach (var (name, value) in new[] { ("id", menuItemId), ("q", quantity) })
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? new StockTake(reader.GetInt32(0), reader.GetInt32(1)) : null;
    }

    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken)
    {
        _settingSnapshot ??= await Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken);
        return _settingSnapshot.TryGetValue(key, out var value) ? value : null;
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        DropSettingSnapshotIfSettingsChanged();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        DropSettingSnapshotIfSettingsChanged();
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void DropSettingSnapshotIfSettingsChanged()
    {
        if (_settingSnapshot is not null && ChangeTracker.Entries<Setting>().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            _settingSnapshot = null;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<int>(OrderConfiguration.NumberSequence).StartsAt(1001);
        modelBuilder.HasSequence<int>(BillConfiguration.NumberSequence).StartsAt(1);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // All timestamps are UTC ("timestamp with time zone", which Npgsql only accepts with Kind = Utc).
        // Store with millisecond precision and read back with Kind = Utc.
        configurationBuilder.Properties<DateTime>()
            .HaveColumnType("timestamp(3) with time zone")
            .HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>()
            .HaveColumnType("timestamp(3) with time zone")
            .HaveConversion<NullableUtcDateTimeConverter>();
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }

    private sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
    {
        public UtcDateTimeConverter()
            : base(v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
        {
        }
    }

    private sealed class NullableUtcDateTimeConverter : ValueConverter<DateTime?, DateTime?>
    {
        public NullableUtcDateTimeConverter()
            : base(
                v => v.HasValue ? (v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime()) : v,
                v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v)
        {
        }
    }
}
