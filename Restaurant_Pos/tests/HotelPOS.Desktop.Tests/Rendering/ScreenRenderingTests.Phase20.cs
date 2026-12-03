using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using HotelPOS.Contracts.Enums;
using HotelPOS.Desktop.Modules.Admin;
using HotelPOS.Desktop.Modules.Billing;
using HotelPOS.Desktop.Modules.Cash;
using HotelPOS.Desktop.Modules.Config;
using HotelPOS.Desktop.Modules.Auth;
using HotelPOS.Desktop.Modules.MenuAdmin;
using HotelPOS.Desktop.Modules.Reports;
using HotelPOS.Desktop.Modules.Tables;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using HotelPOS.Desktop.Shell;
using HotelPOS.Desktop.Tests.Support;
using HotelPOS.Testing;

namespace HotelPOS.Desktop.Tests.Rendering;

// Phase 20 visual check: renders the riskiest Phase 14 screens at the Windows matrix sizes and saves PNGs plus the layout audit.
// Opt-in (HOTELPOS_P20_CAPTURE=1) so the normal suite is unaffected; set HOTELPOS_SCREENS_DIR for the output folder.
public partial class ScreenRenderingTests
{
    [Fact]
    public void Phase20_CaptureScreens()
    {
        if (System.Environment.GetEnvironmentVariable("HOTELPOS_P20_CAPTURE") != "1")
        {
            return;
        }

        var findings = new List<string>();
        var diagnostics = new RenderDiagnostics();
        RunOnUiThread(async () =>
        {
            EnsureApp();
            Directory.CreateDirectory(OutputDirectory);
            s_layoutFindings = findings;
            s_layoutChecked = 0;
            s_truncated.Clear();
            var env = new Environment();
            async Task Shot(ShellViewModel shell, string name, int w, int h, double dpi, bool dark = false)
            {
                shell.ApplyWindowWidth(w);
                if (dark)
                {
                    env.Theme.Apply(ThemeService.Dark);
                }

                await RenderOnceAsync(env, shell, name + (dark ? "-dark" : string.Empty), w, h, dpi);
                if (dark)
                {
                    env.Theme.Apply(ThemeService.Light);
                }
            }

            // ---- login (no shell)
            var login = env.Create<LoginViewModel>();
            await login.OnNavigatedToAsync("Terminal configured. Sign in to continue.");
            login.Username = "waiter1";
            login.ErrorMessage = "Invalid username or password.";
            await RenderOnceAsync(env, login, "p20-login-1024x768", 1024, 768, 96);

            // ---- admin shell
            env.Session.Start(TestData.Login("admin", roles: "Admin"));
            var admin = env.Create<ShellViewModel>();
            await admin.OnNavigatedToAsync(null);
            env.Realtime.Raise(ConnectionStatus.Connected);
            await Shot(admin, "p20-admin-dashboard-1366x768-sidebar232", 1366, 768, 96);
            await Shot(admin, "p20-admin-dashboard-1366x768-sidebar232", 1366, 768, 96, dark: true);
            await Shot(admin, "p20-admin-dashboard-1024x768-rail68", 1024, 768, 96);
            await Shot(admin, "p20-admin-dashboard-1024x768-rail68", 1024, 768, 96, dark: true);
            await Shot(admin, "p20-admin-dashboard-960x600-dpi200", 960, 600, 192);
            await Shot(admin, "p20-admin-dashboard-1093x614-dpi125", 1093, 614, 120);

            await admin.NavigateToAsync(ModuleRegistry.Tables, null);
            await Shot(admin, "p20-tablemap-1024x768", 1024, 768, 96);
            await Shot(admin, "p20-tablemap-1093x614-dpi125", 1093, 614, 120);
            await admin.NavigateToAsync(ModuleRegistry.KitchenDisplay, null);
            await Shot(admin, "p20-kitchen-1366x768", 1366, 768, 96);
            await Shot(admin, "p20-kitchen-1024x768", 1024, 768, 96, dark: true);

            await admin.NavigateToAsync(ModuleRegistry.Users, null);
            var users = (UsersViewModel)admin.CurrentPage!;
            await Shot(admin, "p20-users-1024x768", 1024, 768, 96);
            users.SelectedUser = users.Users[1];
            users.EditCommand.Execute(null);
            await Shot(admin, "p20-users-editor-1366x768", 1366, 768, 96);

            await admin.NavigateToAsync(ModuleRegistry.Menu, null);
            var menu = (MenuAdminViewModel)admin.CurrentPage!;
            menu.Items.SelectedItem = menu.Items.Items[0];
            await menu.Items.EditCommand.ExecuteAsync(null);
            await Shot(admin, "p20-menu-items-1024x768", 1024, 768, 96);
            await Shot(admin, "p20-menu-items-960x600-dpi200", 960, 600, 192, dark: true);

            await admin.NavigateToAsync(ModuleRegistry.Devices, null);
            var devices = (DevicesViewModel)admin.CurrentPage!;
            devices.SelectedDevice = devices.Devices.First();
            await Shot(admin, "p20-devices-1024x768", 1024, 768, 96);
            await Shot(admin, "p20-devices-1366x768-sidebar232", 1366, 768, 96, dark: true);

            await admin.NavigateToAsync(ModuleRegistry.Printers, null);
            await Shot(admin, "p20-printers-1024x768", 1024, 768, 96);
            await Shot(admin, "p20-printers-960x600-dpi200", 960, 600, 192);
            await Shot(admin, "p20-printers-1366x768", 1366, 768, 96, dark: true);

            await admin.NavigateToAsync(ModuleRegistry.DayEnd, null);
            
            await Shot(admin, "p20-dayend-checks-1024x768", 1024, 768, 96);
            await Shot(admin, "p20-dayend-checks-1093x614-dpi125", 1093, 614, 120, dark: true);

            await admin.NavigateToAsync(ModuleRegistry.Reports, null);
            await Shot(admin, "p20-reports-1024x768", 1024, 768, 96);
            await Shot(admin, "p20-reports-1366x768", 1366, 768, 96, dark: true);

            await admin.NavigateToAsync(ModuleRegistry.Shifts, null);
            var shifts = (ShiftsViewModel)admin.CurrentPage!;
            shifts.SelectedShift = shifts.Shifts[1];
            await Shot(admin, "p20-shifts-1024x768", 1024, 768, 96);

            await admin.NavigateToAsync(ModuleRegistry.Import, null);
            await Shot(admin, "p20-import-1024x768", 1024, 768, 96);
            admin.Dispose();

            // ---- waiter table map (touch density)
            env.Theme.ApplyDensity(ThemeService.Comfort);
            env.Session.Start(TestData.Login("waiter1", roles: "Waiter"));
            var waiter = env.Create<ShellViewModel>();
            await waiter.OnNavigatedToAsync(null);
            env.Realtime.Raise(ConnectionStatus.Connected);
            await Shot(waiter, "p20-waiter-home-1024x768", 1024, 768, 96);
            await Shot(waiter, "p20-waiter-home-960x600-dpi200", 960, 600, 192, dark: true);
            waiter.Dispose();
            env.Theme.ApplyDensity(ThemeService.Compact);

            // ---- cashier on a billing terminal
            env.Session.Start(TestData.Login("cashier1", roles: "Cashier"));
            var terminal = env.Settings.Current;
            terminal.DeviceType = DeviceType.Billing;
            env.Settings.Save(terminal);
            var cashier = env.Create<ShellViewModel>();
            await cashier.OnNavigatedToAsync(null);
            env.Realtime.Raise(ConnectionStatus.Connected);
            cashier.HandleShortcut(System.Windows.Input.Key.B, System.Windows.Input.ModifierKeys.Control);
            var workspace = (CashierWorkspaceViewModel)cashier.CurrentPage!;
            await Shot(cashier, "p20-cashier-queue-1366x768-wide", 1366, 768, 96);
            await workspace.SelectAsync(workspace.Bills.Single(b => b.Id == 1));
            var bill = workspace.Detail!;
            bill.Payment!.QuickTenderCommand.Execute(bill.Payment.QuickTenders[3]);
            await Shot(cashier, "p20-cashier-bill-1366x768-wide", 1366, 768, 96);
            await Shot(cashier, "p20-cashier-bill-1366x768-wide", 1366, 768, 96, dark: true);
            await Shot(cashier, "p20-cashier-bill-1024x768-stacked", 1024, 768, 96);
            await Shot(cashier, "p20-cashier-bill-1024x768-stacked", 1024, 768, 96, dark: true);
            await Shot(cashier, "p20-cashier-bill-1093x614-dpi125-stacked", 1093, 614, 120);
            await Shot(cashier, "p20-cashier-bill-960x600-dpi200-stacked", 960, 600, 192);
            await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Refunds);
            await Shot(cashier, "p20-cashier-refunds-1024x768", 1024, 768, 96);
            await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.Shift);
            await Shot(cashier, "p20-cashier-shift-1024x768", 1024, 768, 96);
            await workspace.SelectFilterCommand.ExecuteAsync(QueueFilter.All);
            await cashier.NavigateToAsync(ModuleRegistry.ClosedBills, null);
            var closed = (ClosedBillsViewModel)cashier.CurrentPage!;
            closed.SelectedBill = closed.Bills[0];
            await Shot(cashier, "p20-closed-bills-1024x768", 1024, 768, 96);
            cashier.Dispose();
            terminal.DeviceType = DeviceType.Admin;
            env.Settings.Save(terminal);

            s_layoutFindings = null;
            File.WriteAllLines(Path.Combine(OutputDirectory, "p20-layout-findings.txt"), findings);
            File.WriteAllLines(Path.Combine(OutputDirectory, "p20-truncated.txt"), s_truncated.Distinct());
        }, diagnostics);
    }
}
