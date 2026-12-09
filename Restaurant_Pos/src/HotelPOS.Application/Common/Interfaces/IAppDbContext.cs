using HotelPOS.Domain.Administration;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Cash;
using HotelPOS.Domain.Customers;
using HotelPOS.Domain.Licensing;
using HotelPOS.Domain.Gst;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Kitchen;
using HotelPOS.Domain.Identity;
using HotelPOS.Domain.Menu;
using HotelPOS.Domain.Orders;
using HotelPOS.Domain.Printing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace HotelPOS.Application.Common.Interfaces;

public interface IAppDbContext
{
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DbSet<Device> Devices { get; }
    DbSet<Setting> Settings { get; }
    DbSet<AuditLog> AuditLogs { get; }
    DbSet<Backup> Backups { get; }
    DbSet<IdempotencyRecord> IdempotencyRecords { get; }
    DbSet<PreparationStation> PreparationStations { get; }
    DbSet<PaymentMethod> PaymentMethods { get; }
    DbSet<Section> Sections { get; }
    DbSet<Table> Tables { get; }
    DbSet<Chair> Chairs { get; }
    DbSet<TableJoin> TableJoins { get; }
    DbSet<TableGroup> TableGroups { get; }
    DbSet<TableGroupMember> TableGroupMembers { get; }
    DbSet<WaitlistEntry> WaitlistEntries { get; }
    DbSet<Reservation> Reservations { get; }
    DbSet<ReservationChair> ReservationChairs { get; }
    DbSet<Category> Categories { get; }
    DbSet<Tax> Taxes { get; }
    DbSet<ModifierGroup> ModifierGroups { get; }
    DbSet<ModifierOption> ModifierOptions { get; }
    DbSet<MenuItem> MenuItems { get; }
    DbSet<MenuItemPortion> MenuItemPortions { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<MenuItemModifierGroup> MenuItemModifierGroups { get; }
    DbSet<Order> Orders { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<OrderChair> OrderChairs { get; }
    DbSet<OrderBatchKey> OrderBatchKeys { get; }
    DbSet<OrderConsolidation> OrderConsolidations { get; }
    DbSet<KitchenOrder> KitchenOrders { get; }
    DbSet<KitchenVoidTicket> KitchenVoidTickets { get; }
    DbSet<KitchenOrderAmendment> KitchenOrderAmendments { get; }
    DbSet<KitchenOrderItem> KitchenOrderItems { get; }
    DbSet<Discount> Discounts { get; }
    DbSet<Bill> Bills { get; }
    DbSet<BillItem> BillItems { get; }
    DbSet<Payment> Payments { get; }
    DbSet<InvoiceCounter> InvoiceCounters { get; }
    DbSet<DocumentTemplate> DocumentTemplates { get; }
    DbSet<PrintLogEntry> PrintLogs { get; }
    DbSet<Denomination> Denominations { get; }
    DbSet<CashShift> CashShifts { get; }
    DbSet<CashShiftCount> CashShiftCounts { get; }
    DbSet<CashMovement> CashMovements { get; }
    DbSet<CashShiftRevision> CashShiftRevisions { get; }
    DbSet<CashAdjustment> CashAdjustments { get; }
    DbSet<CashShiftMethodCount> CashShiftMethodCounts { get; }
    DbSet<NonTillCollection> NonTillCollections { get; }
    DbSet<BusinessDayClose> BusinessDayCloses { get; }
    DbSet<PeriodClose> PeriodCloses { get; }
    DbSet<ServerLicense> ServerLicenses { get; }
    DbSet<Customer> Customers { get; }
    DbSet<ImportBatch> ImportBatches { get; }
    DbSet<ImportEntry> ImportEntries { get; }
    DbSet<HotelPOS.Domain.Finance.Expense> Expenses { get; }
    DbSet<HotelPOS.Domain.Finance.ExpenseCategory> ExpenseCategories { get; }

    DatabaseFacade Database { get; }

    ChangeTracker ChangeTracker { get; }

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    // SELECT ... FOR UPDATE on the table row, held until the command's transaction ends. Seating commands call it first.
    Task LockTableAsync(int tableId, CancellationToken cancellationToken = default);

    // SELECT ... FOR UPDATE on the bill row, held until the command's transaction ends. Bill commands take it before they read
    // the bill, so two commands on one bill run one after the other and the second reads what the first committed.
    Task LockBillAsync(int billId, CancellationToken cancellationToken = default);

    // SELECT ... FOR UPDATE on the order row, held until the command's transaction ends. Bill commands (after the bill lock) and
    // kitchen ticket commands take it before they read the order, so a payment and the last ticket leaving the pass never both
    // miss the close of the order (client UAT 2026-12-09, scenario I). A dine-in order's table row is locked first (table before order,
    // as the seating commands do), so the two lock orders never cross. No-op outside a transaction.
    Task LockOrderAsync(int orderId, CancellationToken cancellationToken = default);

    // STK-009: reserves portions of a counted dish with ONE statement (lock the row, check, update, RETURNING the count before and
    // after). Exact items need enough left, Approximate ones stop at zero. Null when the dish is off, not counted or short.
    Task<StockTake?> TakeStockAsync(int menuItemId, int quantity, CancellationToken cancellationToken = default);
}

// The count of a dish before and after a reservation (see IAppDbContext.TakeStockAsync).
public sealed record StockTake(int Previous, int Remaining);
