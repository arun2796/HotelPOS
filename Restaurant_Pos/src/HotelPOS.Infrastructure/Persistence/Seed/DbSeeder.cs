using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Administration;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Cash;
using HotelPOS.Domain.Floor;
using HotelPOS.Domain.Identity;
using HotelPOS.Domain.Menu;
using HotelPOS.Domain.Printing;
using HotelPOS.Application.Features.Templates;
using HotelPOS.Contracts.Print;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Infrastructure.Persistence.Seed;

public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public string AdminPassword { get; set; } = string.Empty;

    public bool DemoData { get; set; }

    public string DemoPassword { get; set; } = "Pass@123";
}

public sealed class DbSeeder
{
    public const string DefaultAdminUsername = "admin";

    private readonly AppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly ILogger<DbSeeder> _logger;

    public DbSeeder(AppDbContext db, IPasswordHasher hasher, ILogger<DbSeeder> logger)
    {
        _db = db;
        _hasher = hasher;
        _logger = logger;
    }

    public static IReadOnlyList<Setting> DefaultSettings() => new[]
    {
        new Setting(SettingKeys.RestaurantName, "HotelPOS Restaurant", SettingDataType.String, "Name printed on invoices and shown on all terminals.", true),
        new Setting(SettingKeys.Address, string.Empty, SettingDataType.String, "Address printed on invoices.", true),
        new Setting(SettingKeys.Phone, string.Empty, SettingDataType.String, "Phone number printed on invoices.", true),
        new Setting(SettingKeys.Gstin, string.Empty, SettingDataType.String, "GSTIN / tax registration number printed on invoices.", true),
        new Setting(SettingKeys.CurrencySymbol, "₹", SettingDataType.String, "Currency symbol shown on screens and documents.", true),
        new Setting(SettingKeys.InvoicePrefix, "INV-", SettingDataType.String, "Prefix of invoice numbers.", false),
        new Setting(SettingKeys.InvoiceResetPolicy, "Yearly", SettingDataType.String, "When invoice numbering restarts: Never, Yearly or Monthly.", false),
        new Setting(SettingKeys.RoundOffTotals, "true", SettingDataType.Bool, "Round bill totals to whole currency units.", true),
        new Setting(SettingKeys.BusinessDayStartTime, "04:00", SettingDataType.Time, "Local time at which a new business day starts (HH:mm).", true),
        new Setting(SettingKeys.DayEndReminderTime, "23:00", SettingDataType.Time, "Local time at which managers are reminded if the business day is still open (HH:mm).", true),
        new Setting(SettingKeys.KitchenWarnMinutes, "10", SettingDataType.Int, "Kitchen ticket turns amber after this many minutes.", true),
        new Setting(SettingKeys.KitchenLateMinutes, "20", SettingDataType.Int, "Kitchen ticket turns red after this many minutes.", true),
        new Setting(SettingKeys.AutoCloseOnFullPayment, "true", SettingDataType.Bool, "Close the order and release the table when the bill is fully paid.", true),
        new Setting(SettingKeys.ReceiptFooter, "Thank you! Visit again.", SettingDataType.String, "Footer text on invoices and receipts.", true),
        new Setting(SettingKeys.MenuVersion, "1", SettingDataType.Int, "Incremented on every menu change (managed by the system).", true),
        new Setting(SettingKeys.TaxSplitDisplay, "CGST_SGST", SettingDataType.String, "How tax is shown on invoices: SINGLE or CGST_SGST.", true),
        new Setting(SettingKeys.AllowAnyWaiterToEditOrders, "false", SettingDataType.Bool, "Let any waiter change or cancel another waiter's order (managers always can).", true),
        new Setting(SettingKeys.MaxCashierDiscountPercent, "10", SettingDataType.Decimal, "Largest discount (percent of the bill) a cashier may give without manager approval.", true),
        new Setting(SettingKeys.AllowBillBeforeReady, "false", SettingDataType.Bool, "Allow requesting the bill before every kitchen ticket is ready (drinks-only tables).", true),
        new Setting(SettingKeys.PrintInvoiceCopies, "1", SettingDataType.Int, "Copies printed when an invoice is finalized (1-5).", true),
        new Setting(SettingKeys.KotShowPrices, "false", SettingDataType.Bool, "Print item prices on kitchen tickets.", true),
        new Setting(SettingKeys.DefaultPackagingCharge, "0", SettingDataType.Decimal, "Packing charge added to each parcel item that has no packing charge of its own (0 = none).", true),
        new Setting(SettingKeys.ReservationGraceMinutes, "15", SettingDataType.Int, "Minutes after reservation start time before reserved chairs auto-release if the guest has not arrived.", true),
        new Setting(SettingKeys.LockoutThreshold, "5", SettingDataType.Int, "Consecutive failed login attempts before account lockout.", true),
        new Setting(SettingKeys.AuditRetentionDays, "0", SettingDataType.Int, "Delete audit entries older than this many days (0 keeps everything).", false),
        new Setting(SettingKeys.BackupEnabled, "true", SettingDataType.Bool, "Take the daily database backup automatically.", false),
        new Setting(SettingKeys.BackupTime, "03:30", SettingDataType.Time, "Local time of the daily backup (HH:mm), before the business day starts.", false),
        new Setting(SettingKeys.BackupRetentionDays, "14", SettingDataType.Int, "Delete backups older than this many days (at least 1).", false),
        new Setting(SettingKeys.BackupPath, "", SettingDataType.String, "Folder for backups; empty uses the server default (Backup:DefaultPath in appsettings).", false),
        new Setting(SettingKeys.LockoutMinutes, "15", SettingDataType.Int, "Duration in minutes an account remains locked out.", true),
        new Setting(SettingKeys.PasswordMinLength, "8", SettingDataType.Int, "Shortest password allowed for new and reset passwords (8 to 100).", true),
        new Setting(SettingKeys.PasswordRequireLetter, "true", SettingDataType.Bool, "New passwords must contain a letter.", true),
        new Setting(SettingKeys.PasswordRequireDigit, "true", SettingDataType.Bool, "New passwords must contain a digit.", true),
        new Setting(SettingKeys.PasswordRequireUpperAndLower, "false", SettingDataType.Bool, "New passwords must contain both an upper case and a lower case letter.", true),
        new Setting(SettingKeys.PasswordRequireSymbol, "false", SettingDataType.Bool, "New passwords must contain a symbol such as ! or #.", true),
        new Setting(SettingKeys.UpiVpa, string.Empty, SettingDataType.String, "UPI ID (VPA) for the payment QR on invoices, e.g. restaurant@okbank. Empty prints no QR.", false),
        new Setting(SettingKeys.UpiPayeeName, string.Empty, SettingDataType.String, "Payee name in the UPI payment QR; empty uses the restaurant name.", false),
        new Setting(SettingKeys.LogoFile, string.Empty, SettingDataType.String, "Logo for invoices and PDFs (managed by Print templates).", false),
        new Setting(SettingKeys.PdfPaper, "A4", SettingDataType.String, "Paper of invoice and receipt PDFs when the template uses a thermal roll: A4, A5 or 80mm.", false),
        new Setting(SettingKeys.DefaultSacCode, "996331", SettingDataType.String, "SAC code printed for restaurant service when the template shows the HSN/SAC column.", false),
        new Setting(SettingKeys.GstB2clThreshold, "100000", SettingDataType.Decimal, "GST: an inter-state invoice to an unregistered buyer above this value is reported as B2CL (the portal limit is Rs 1,00,000 from 1 Aug 2024; Rs 2,50,000 before).", false),
        new Setting(SettingKeys.CashVarianceApprovalLimit, "100", SettingDataType.Decimal, "A shift whose counted cash differs from the expected cash by more than this needs a manager's approval to close.", true),
        new Setting(SettingKeys.CashPayOutApprovalLimit, "1000", SettingDataType.Decimal, "Pay-outs and till vouchers above this amount need a manager's approval.", true),
        new Setting(SettingKeys.CashBlindCount, "false", SettingDataType.Bool, "Cashiers count the drawer before they see the expected cash (blind count).", true),
        new Setting(SettingKeys.CashSharedDrawer, "false", SettingDataType.Bool, "One drawer shared by whoever is signed in on the terminal. Off (default): cash and every other payment belong to the shift of the cashier who took it.", true),
        new Setting(SettingKeys.CashRequireShiftForNonCash, "true", SettingDataType.Bool, "UPI, card and other payments also need an open shift of the cashier taking them (a manager may record one without a shift, audited).", true),
        new Setting(SettingKeys.CashAttributionCutoverUtc, string.Empty, SettingDataType.String, "System: payments recorded after this UTC instant carry their shift id; earlier non-cash payments are matched to a shift by terminal and time.", false),
        new Setting(SettingKeys.BillingInvoiceResetPeriod, "Calendar", SettingDataType.String, "When the invoice counter restarts under the Yearly policy: Calendar (January) or FinancialYear (April). Confirm with the accountant.", true),
        new Setting(SettingKeys.BusinessTimeZoneId, "Asia/Kolkata", SettingDataType.String, "Time zone of the business day and of invoice numbers (IANA or Windows id). Empty or unknown falls back to the server's zone.", true),
        new Setting(SettingKeys.FloorReleaseChairsOn, "Departure", SettingDataType.String, "When a group's chairs are released: Departure (after the guests leave, default) or Payment (as soon as the bill is paid).", true),
        new Setting(SettingKeys.FloorPaidSeatedReleaseMinutes, "15", SettingDataType.Int, "No longer used: a paid group stays seated until a waiter, cashier or manager marks it departed (owner decision, BD-29). Kept so older settings files still load.", true),
        new Setting(SettingKeys.FloorCleaningRequired, "false", SettingDataType.Bool, "Chairs go to Cleaning after the guests leave and stay blocked until someone marks them clean.", true),
        new Setting(SettingKeys.FloorDraftHoldMinutes, "20", SettingDataType.Int, "Minutes an unsent order may hold its chairs and bill letter before they are released.", true),
        new Setting(SettingKeys.KitchenDelayMinutes, "15", SettingDataType.Int, "A kitchen ticket still New or Preparing after this many minutes is flagged delayed.", true),
        new Setting(SettingKeys.KitchenPickupReminderMinutes, "5", SettingDataType.Int, "Ready food nobody has collected after this many minutes re-pings the waiter and the managers (0 = off).", true),
        new Setting(SettingKeys.KitchenAllowCounterHandover, "true", SettingDataType.Bool, "A cashier or manager may hand over ready takeaway or delivery food at the counter.", true),
        new Setting(SettingKeys.KitchenRecallNeedsApproval, "false", SettingDataType.Bool, "Recalling a Ready ticket to the stove needs a manager approval (a reason is always required).", true),
        new Setting(SettingKeys.DefaultTaxId, "0", SettingDataType.Int, "Id of the tax a NEW menu item gets when an import row leaves Tax blank (0 = none set: such rows are refused instead of silently taxed at 0%).", true),
        new Setting(SettingKeys.DeviceCredentialsEnforced, "false", SettingDataType.Bool, "Terminals must present their server-issued device secret to sign in (SEC-001). Off during the transition so terminals that predate device secrets still work; turn on once every terminal has signed in once.", false),
    };

    // Current Indian notes and coins; an admin can add, relabel or deactivate them in Billing setup.
    public static IReadOnlyList<Denomination> DefaultDenominations() => new[]
    {
        new Denomination(2000m, "₹2000", DenominationKind.Note, 1),
        new Denomination(500m, "₹500", DenominationKind.Note, 2),
        new Denomination(200m, "₹200", DenominationKind.Note, 3),
        new Denomination(100m, "₹100", DenominationKind.Note, 4),
        new Denomination(50m, "₹50", DenominationKind.Note, 5),
        new Denomination(20m, "₹20", DenominationKind.Note, 6),
        new Denomination(10m, "₹10", DenominationKind.Note, 7),
        new Denomination(20m, "₹20 coin", DenominationKind.Coin, 8),
        new Denomination(10m, "₹10 coin", DenominationKind.Coin, 9),
        new Denomination(5m, "₹5 coin", DenominationKind.Coin, 10),
        new Denomination(2m, "₹2 coin", DenominationKind.Coin, 11),
        new Denomination(1m, "₹1 coin", DenominationKind.Coin, 12),
    };

    public async Task SeedAsync(SeedOptions options, CancellationToken cancellationToken = default)
    {
        await SeedRolesAsync(cancellationToken);
        await SeedAdminAsync(options, cancellationToken);
        await SeedSettingsAsync(cancellationToken);
        await SeedPaymentMethodsAsync(cancellationToken);
        await SeedStationsAsync(cancellationToken);
        await SeedTemplatesAsync(cancellationToken);
        await SeedDenominationsAsync(cancellationToken);
        await SeedExpenseCategoriesAsync(cancellationToken);
        if (options.DemoData)
        {
            await SeedDemoUsersAsync(options.DemoPassword, cancellationToken);
            await SeedDemoFloorAsync(cancellationToken);
            await SeedDemoMenuAsync(cancellationToken);
        }
    }

    private async Task SeedRolesAsync(CancellationToken cancellationToken)
    {
        var descriptions = new Dictionary<string, string>
        {
            [Roles.Admin] = "Full access including users, settings and devices.",
            [Roles.Manager] = "Floor and menu management, approvals, reports.",
            [Roles.Waiter] = "Tables and orders.",
            [Roles.Kitchen] = "Kitchen display and item availability.",
            [Roles.Cashier] = "Billing and payments.",
        };

        var existing = await _db.Roles.Select(r => r.Name).ToListAsync(cancellationToken);
        var created = Roles.All.Except(existing).Select(name => new Role(name, descriptions[name], isSystem: true)).ToList();
        if (created.Count > 0)
        {
            _db.Roles.AddRange(created);
            await _db.SaveChangesAsync(cancellationToken);

            // Defaults only for roles created just now: on later starts an admin's edits (removals included) must stand.
            // Databases that had roles before Phase 9 got their defaults from the Phase09_Security migration.
            foreach (var role in created)
            {
                foreach (var permission in RolePermissionMap.For(new[] { role.Name }))
                {
                    _db.RolePermissions.Add(new RolePermission(role.Id, permission));
                }
            }

            await _db.SaveChangesAsync(cancellationToken);
        }

        // HPOS-F002: Ensure Admin cannot mutate kitchen tickets via stale RolePermissions, and grant KitchenView
        // on existing databases for Admin/Manager/Kitchen roles.
        var monitorRoles = await _db.Roles
            .Include(r => r.Permissions)
            .Where(r => r.Name == Roles.Admin || r.Name == Roles.Manager || r.Name == Roles.Kitchen)
            .ToListAsync(cancellationToken);
        var updated = false;
        foreach (var role in monitorRoles)
        {
            if (role.Name == Roles.Admin)
            {
                var stale = role.Permissions.Where(p => Permissions.NotForAdmin.Contains(p.Permission)).ToList();
                if (stale.Count > 0)
                {
                    _db.RolePermissions.RemoveRange(stale);
                    updated = true;
                }
            }

            if (!role.Permissions.Any(p => p.Permission == Permissions.KitchenView))
            {
                _db.RolePermissions.Add(new RolePermission(role.Id, Permissions.KitchenView));
                updated = true;
            }
        }

        // Phase 8: kitchen.handover / kitchen.recall are new. A database that has never seen one of them (no role holds it) gets the
        // defaults once; after that an admin's removals stand (the grant never repeats while any role still holds the permission).
        foreach (var permission in new[] { Permissions.KitchenHandover, Permissions.KitchenRecall })
        {
            if (await _db.RolePermissions.AnyAsync(rp => rp.Permission == permission, cancellationToken))
            {
                continue;
            }

            var holders = RoleNames.Where(r => RolePermissionMap.For(new[] { r }).Contains(permission)).ToList();
            var targets = await _db.Roles.Where(r => holders.Contains(r.Name)).Select(r => r.Id).ToListAsync(cancellationToken);
            foreach (var roleId in targets)
            {
                _db.RolePermissions.Add(new RolePermission(roleId, permission));
                updated = true;
            }
        }

        // Phase 12 (SEC-003): the permissions that replaced role-name gates are granted once, to exactly the roles that used to pass the
        // old gate (Admin is handled below). Same rule as above: only while no role holds the permission yet, so later removals stand.
        foreach (var permission in Permissions.AddedInPhase12)
        {
            if (await _db.RolePermissions.AnyAsync(rp => rp.Permission == permission, cancellationToken))
            {
                continue;
            }

            var holders = RoleNames
                .Where(r => r != Roles.Admin && RolePermissionMap.For(new[] { r }).Contains(permission))
                .ToList();
            var targets = await _db.Roles.Where(r => holders.Contains(r.Name)).Select(r => r.Id).ToListAsync(cancellationToken);
            foreach (var roleId in targets)
            {
                _db.RolePermissions.Add(new RolePermission(roleId, permission));
                updated = true;
            }
        }

        // SEC-007: there is no Admin role bypass any more, so Admin must hold every permission it may have as ordinary rows. Admin's
        // permissions are protected (cannot be edited), so this only ever adds what a newer build introduced.
        var adminRole = monitorRoles.FirstOrDefault(r => r.Name == Roles.Admin);
        if (adminRole is not null)
        {
            foreach (var permission in Permissions.All.Where(p => !Permissions.NotForAdmin.Contains(p)))
            {
                if (adminRole.Permissions.All(p => p.Permission != permission)
                    && !_db.RolePermissions.Local.Any(rp => rp.RoleId == adminRole.Id && rp.Permission == permission))
                {
                    _db.RolePermissions.Add(new RolePermission(adminRole.Id, permission));
                    updated = true;
                }
            }
        }

        if (updated)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    private static readonly string[] RoleNames = { Roles.Admin, Roles.Manager, Roles.Waiter, Roles.Kitchen, Roles.Cashier };

    private async Task SeedAdminAsync(SeedOptions options, CancellationToken cancellationToken)
    {
        var anyAdmin = await _db.Users.AnyAsync(u => u.UserRoles.Any(ur => ur.Role!.Name == Roles.Admin), cancellationToken);
        if (anyAdmin)
        {
            return;
        }

        var password = options.AdminPassword;
        if (string.IsNullOrWhiteSpace(password))
        {
            // Never a well-known default: anything on the LAN could sign in as the administrator until it was changed.
            throw new StartupCheckException(
                $"No administrator account exists yet and Seed:AdminPassword is empty. Set it (the installer asks for it; "
                + "scripts\\configure-server.ps1 -AdminPassword) and start the service again; the password must be changed at the first sign-in.");
        }

        var adminRole = await _db.Roles.SingleAsync(r => r.Name == Roles.Admin, cancellationToken);
        var admin = new User(DefaultAdminUsername, "Administrator", _hasher.Hash(password), mustChangePassword: true);
        admin.SetRoles(new[] { adminRole });
        _db.Users.Add(admin);
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Seeded administrator account '{Admin}'", DefaultAdminUsername);
    }

    private async Task SeedSettingsAsync(CancellationToken cancellationToken)
    {
        var existing = await _db.Settings.Select(s => s.Key).ToListAsync(cancellationToken);
        foreach (var setting in DefaultSettings().Where(s => !existing.Contains(s.Key)))
        {
            // The first start with Phase 10 fixes the cut-over: payments from now on carry their shift id (BD-06/07, SHF-003).
            _db.Settings.Add(setting.Key == SettingKeys.CashAttributionCutoverUtc
                ? new Setting(setting.Key, DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture), setting.DataType, setting.Description, setting.IsPublic)
                : setting);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedPaymentMethodsAsync(CancellationToken cancellationToken)
    {
        var defaults = new[]
        {
            new PaymentMethod("Cash", PaymentMethodCodes.Cash, requiresReference: false, sortOrder: 1),
            new PaymentMethod("Card", PaymentMethodCodes.Card, requiresReference: true, sortOrder: 2),
            new PaymentMethod("UPI", PaymentMethodCodes.Upi, requiresReference: true, sortOrder: 3),
            new PaymentMethod("Wallet", PaymentMethodCodes.Wallet, requiresReference: true, sortOrder: 4),
        };

        var existing = await _db.PaymentMethods.Select(p => p.Code).ToListAsync(cancellationToken);
        foreach (var method in defaults.Where(m => !existing.Contains(m.Code)))
        {
            _db.PaymentMethods.Add(method);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    // Version 1 of every document type reproduces the Phase 7 output; only types without any version get one, so an
    // owner's versions (and which one is active) are never touched.
    private async Task SeedTemplatesAsync(CancellationToken cancellationToken)
    {
        var existing = await _db.DocumentTemplates.Select(t => t.DocumentType).Distinct().ToListAsync(cancellationToken);
        foreach (var type in Enum.GetValues<PrintDocumentType>().Where(t => !existing.Contains(t)))
        {
            var template = new DocumentTemplate(type, 1, "Standard", TemplateJson.Serialize(TemplateLayout.DefaultFor(type)), DateTime.UtcNow, null);
            template.Activate(DateTime.UtcNow, null);
            _db.DocumentTemplates.Add(template);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedStationsAsync(CancellationToken cancellationToken)
    {
        if (!await _db.PreparationStations.AnyAsync(cancellationToken))
        {
            // The client's two kitchen sources: Main (batch / pre-cooked) and Live (made to order: tandoor, flat-top).
            _db.PreparationStations.Add(new PreparationStation("Main Kitchen", "MAIN", 1));
            _db.PreparationStations.Add(new PreparationStation("Live Kitchen", "LIVE", 2));
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    // Only into an empty master: once an admin has edited the notes, nothing is re-added.
    private async Task SeedDenominationsAsync(CancellationToken cancellationToken)
    {
        if (!await _db.Denominations.AnyAsync(cancellationToken))
        {
            _db.Denominations.AddRange(DefaultDenominations());
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task SeedExpenseCategoriesAsync(CancellationToken cancellationToken)
    {
        var defaults = new[]
        {
            new HotelPOS.Domain.Finance.ExpenseCategory("Food Supplies", "Raw ingredients, vegetables, meat, groceries", 1),
            new HotelPOS.Domain.Finance.ExpenseCategory("Beverages", "Milk, soft drinks, juices, coffee, tea", 2),
            new HotelPOS.Domain.Finance.ExpenseCategory("Utilities", "Electricity, water, gas, internet", 3),
            new HotelPOS.Domain.Finance.ExpenseCategory("Maintenance", "Repairs, equipment servicing, kitchen maintenance", 4),
            new HotelPOS.Domain.Finance.ExpenseCategory("Salaries & Wages", "Staff advances, daily wages, temporary labor", 5),
            new HotelPOS.Domain.Finance.ExpenseCategory("Miscellaneous", "Cleaning materials, stationery, local transport", 6),
        };

        var existing = await _db.ExpenseCategories.Select(c => c.Name).ToListAsync(cancellationToken);
        foreach (var category in defaults.Where(c => !existing.Contains(c.Name)))
        {
            _db.ExpenseCategories.Add(category);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedDemoUsersAsync(string password, CancellationToken cancellationToken)
    {
        var demo = new (string Username, string DisplayName, string Role)[]
        {
            ("manager1", "Meena (Manager)", Roles.Manager),
            ("waiter1", "Arun (Waiter)", Roles.Waiter),
            ("waiter2", "Divya (Waiter)", Roles.Waiter),
            ("kitchen1", "Ravi (Kitchen)", Roles.Kitchen),
            ("cashier1", "Priya (Cashier)", Roles.Cashier),
        };

        var roles = await _db.Roles.ToDictionaryAsync(r => r.Name, cancellationToken);
        var existing = await _db.Users.Select(u => u.NormalizedUsername).ToListAsync(cancellationToken);
        foreach (var (username, displayName, role) in demo.Where(d => !existing.Contains(User.Normalize(d.Username))))
        {
            var user = new User(username, displayName, _hasher.Hash(password), mustChangePassword: false);
            user.SetRoles(new[] { roles[role] });
            _db.Users.Add(user);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedDemoFloorAsync(CancellationToken cancellationToken)
    {
        // Only on an empty floor: once an admin has edited sections, the demo layout is never re-added.
        if (await _db.Sections.AnyAsync(cancellationToken))
        {
            return;
        }

        var layout = new (string Section, int SortOrder, (string Code, int Capacity, int TableSort, bool IsActive)[] Tables)[]
        {
            ("Ground Floor", 1, new[] { "T01", "T02", "T03", "T04", "T05", "T06", "T07", "T08" }.Select((c, i) => (c, 4, i + 1, true))
                .Concat(new[] { ("01", 6, 9, true), ("02", 5, 10, true) }).ToArray()),
            ("First Floor", 2, new[] { "T11", "T12", "T13", "T14" }.Select((c, i) => (c, 6, i + 1, true)).ToArray()),
            ("Outdoor", 3, new[] { "O01", "O02", "O03", "O04" }.Select((c, i) => (c, 2, i + 1, true)).ToArray()),
            ("AC", 4, new[]
            {
                ("A", 4, 1, true),
                ("B", 5, 2, true),
                ("C", 6, 3, true),
                ("D", 4, 4, true),
                ("E", 4, 5, false),
                ("F", 4, 6, false),
                ("G", 4, 7, false),
                ("H", 4, 8, false),
            }),
        };

        foreach (var (name, sortOrder, tables) in layout)
        {
            var section = new Section(name, sortOrder);
            _db.Sections.Add(section);
            await _db.SaveChangesAsync(cancellationToken);
            foreach (var (code, capacity, tableSort, isActive) in tables)
            {
                _db.Tables.Add(new Table(code, null, section.Id, capacity, tableSort, isActive));
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Seeded demo floor: {Sections} sections", layout.Length);
    }

    private async Task SeedDemoMenuAsync(CancellationToken cancellationToken)
    {
        // Only on an empty menu, so it never re-adds what an admin removed.
        if (await _db.Categories.AnyAsync(cancellationToken))
        {
            return;
        }

        var kitchen = await _db.PreparationStations.FirstAsync(s => s.Code == "MAIN", cancellationToken);
        var bar = await _db.PreparationStations.FirstOrDefaultAsync(s => s.Code == "BAR", cancellationToken);
        if (bar is null)
        {
            bar = new PreparationStation("Bar", "BAR", 2);
            _db.PreparationStations.Add(bar);
        }

        var gst5 = new Tax("GST 5%", "GST5", 5m);
        var gst18 = new Tax("GST 18%", "GST18", 18m);
        _db.Taxes.AddRange(gst5, gst18);

        var spice = new ModifierGroup("Spice level", minSelections: 1, maxSelections: 1);
        var addOns = new ModifierGroup("Add-ons", minSelections: 0, maxSelections: 3);
        var sugar = new ModifierGroup("Sugar", minSelections: 0, maxSelections: 1);
        _db.ModifierGroups.AddRange(spice, addOns, sugar);
        await _db.SaveChangesAsync(cancellationToken);

        _db.ModifierOptions.AddRange(
            new ModifierOption(spice.Id, "Mild", 0m, 1),
            new ModifierOption(spice.Id, "Medium", 0m, 2),
            new ModifierOption(spice.Id, "Spicy", 0m, 3),
            new ModifierOption(addOns.Id, "Extra raita", 30m, 1),
            new ModifierOption(addOns.Id, "Boiled egg", 20m, 2),
            new ModifierOption(addOns.Id, "Extra gravy", 40m, 3),
            new ModifierOption(sugar.Id, "Less sugar", 0m, 1),
            new ModifierOption(sugar.Id, "No sugar", 0m, 2));

        var menu = new (string Category, (string Name, string Code, decimal Price, bool Spicy, bool AddOns, bool Bar, bool Sugar)[] Items)[]
        {
            ("Starters", new[]
            {
                ("Chicken 65", "S01", 220m, true, false, false, false),
                ("Paneer Tikka", "S02", 240m, true, false, false, false),
                ("Gobi Manchurian", "S03", 180m, true, false, false, false),
                ("Veg Spring Roll", "S04", 160m, false, false, false, false),
            }),
            ("Biryani", new[]
            {
                ("Chicken Biryani", "B01", 260m, true, true, false, false),
                ("Mutton Biryani", "B02", 340m, true, true, false, false),
                ("Veg Biryani", "B03", 200m, true, true, false, false),
                ("Egg Biryani", "B04", 210m, true, true, false, false),
            }),
            ("Breads", new[]
            {
                ("Butter Naan", "N01", 50m, false, false, false, false),
                ("Garlic Naan", "N02", 60m, false, false, false, false),
                ("Tandoori Roti", "N03", 30m, false, false, false, false),
                ("Kerala Parotta", "N04", 40m, false, false, false, false),
            }),
            ("Beverages", new[]
            {
                ("Masala Chai", "D01", 30m, false, false, true, true),
                ("Filter Coffee", "D02", 40m, false, false, true, true),
                ("Fresh Lime Soda", "D03", 60m, false, false, true, true),
                ("Mango Lassi", "D04", 90m, false, false, true, true),
            }),
            ("Desserts", new[]
            {
                ("Gulab Jamun", "E01", 80m, false, false, false, false),
                ("Rasmalai", "E02", 110m, false, false, false, false),
                ("Kulfi", "E03", 90m, false, false, false, false),
            }),
        };

        var categoryOrder = 0;
        foreach (var (categoryName, items) in menu)
        {
            var category = new Category(categoryName, ++categoryOrder);
            _db.Categories.Add(category);
            await _db.SaveChangesAsync(cancellationToken);

            var itemOrder = 0;
            foreach (var (name, code, price, spicy, withAddOns, atBar, withSugar) in items)
            {
                var item = new MenuItem(category.Id, name, code, null, price, gst5.Id, atBar ? bar.Id : kitchen.Id, ++itemOrder);
                var groups = new List<int>();
                if (spicy)
                {
                    groups.Add(spice.Id);
                }

                if (withAddOns)
                {
                    groups.Add(addOns.Id);
                }

                if (withSugar)
                {
                    groups.Add(sugar.Id);
                }

                item.SetModifierGroups(groups);
                _db.MenuItems.Add(item);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Seeded demo menu: {Categories} categories, {Items} items", menu.Length, menu.Sum(c => c.Items.Length));
    }
}
