using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Identity;

namespace HotelPOS.Application.Features.Security;

// Who may carry out an approval-requiring action unasked, and who may approve it for someone else: the holders of the
// action's permission. Reopening an invoiced bill is as sensitive as voiding it. A discount over the cashier limit has
// no permission of its own (billing.discount only allows discounting at all), so it stays with Manager and Admin.
internal static class ApprovalRules
{
    public static string? PermissionFor(string actionType) => actionType.ToLowerInvariant() switch
    {
        ApprovalActions.Void => Permissions.BillingVoid,
        ApprovalActions.Reopen => Permissions.BillingVoid,
        ApprovalActions.Refund => Permissions.BillingRefund,
        ApprovalActions.CashVariance => Permissions.ShiftManage,
        ApprovalActions.PayOut => Permissions.ShiftManage,
        ApprovalActions.ReopenShift => Permissions.ShiftManage,
        ApprovalActions.ReopenDay => Permissions.DayEndRun,
        ApprovalActions.NoShift => Permissions.ShiftManage,
        ApprovalActions.PaymentReverse => Permissions.BillingRefund,
        _ => null,
    };

    public static bool CallerMayAct(ICurrentUser caller, string actionType) =>
        PermissionFor(actionType) is { } permission
            ? caller.HasPermission(permission)
            : caller.HasPermission(Permissions.BillingDiscountsManage);

    public static async Task<bool> MayApproveAsync(
        User approver,
        string actionType,
        RolePermissions permissions,
        CancellationToken cancellationToken)
    {
        var permission = PermissionFor(actionType) ?? Permissions.BillingDiscountsManage;
        var granted = await permissions.ForRolesAsync(approver.RoleNames, cancellationToken);
        return granted.Contains(permission, StringComparer.Ordinal);
    }
}
