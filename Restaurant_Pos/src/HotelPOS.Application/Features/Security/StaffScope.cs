using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Security;

namespace HotelPOS.Application.Features.Security;

// SEC-003 (Phase 12 gap): handler-internal ownership / visibility rules read permissions, not role names. The default role
// seeds make every helper return what the old IsInRole(...) checks returned; a custom role now behaves by what it holds.
internal static class StaffScope
{
    // Takes orders but holds no manager or cashier power: sees and edits only own orders (unless the setting allows any).
    // Was: Waiter role and not Cashier / Manager / Admin.
    public static bool IsWaiterOnly(ICurrentUser user) =>
        user.HasPermission(Permissions.OrdersCreate)
        && !user.HasPermission(Permissions.OrdersEditAny)
        && !user.HasPermission(Permissions.BillingOperate);

    // Manager-level billing authority: override a bill held by someone else, withdraw others' requests. Was Manager or Admin.
    public static bool IsBillingManager(ICurrentUser user) => user.HasPermission(Permissions.BillingVoid);

    // Counter staff: sees every bill letter, prints any invoice. Was Cashier, Manager or Admin.
    public static bool IsDesk(ICurrentUser user) => user.HasPermission(Permissions.BillingOperate);

    // Sees other terminals' print failures, completes or reprints a copy printed elsewhere. Was Manager or Admin.
    public static bool IsPrintSupervisor(ICurrentUser user) => user.HasPermission(Permissions.AuditView);
}
