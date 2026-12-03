using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Floor;

namespace HotelPOS.Application.Common.Results;

public static class AppErrors
{
    public static AppError NotFound(string entity, object id) =>
        new(ErrorCodes.NotFound, $"{entity} '{id}' was not found.");

    public static AppError Validation(string message, IReadOnlyList<ApiError> details) =>
        new(ErrorCodes.ValidationError, message) { Details = details };

    public static AppError Validation(string field, string message) =>
        new(ErrorCodes.ValidationError, message) { Details = new[] { new ApiError(ErrorCodes.ValidationError, message, field) } };

    public static AppError Unauthenticated(string message = "Your session has expired. Please log in again.") =>
        new(ErrorCodes.Unauthenticated, message);

    public static AppError InvalidCredentials() =>
        new(ErrorCodes.InvalidCredentials, "Invalid username or password.");

    public static AppError AccountDisabled() =>
        new(ErrorCodes.AccountDisabled, "This account is disabled. Contact your manager.");

    public static AppError AccountLocked() =>
        new(ErrorCodes.AccountLocked, "This account is temporarily locked. Try again later or contact your manager.");

    public static AppError DeviceDisabled(string deviceName) =>
        new(ErrorCodes.DeviceDisabled, $"Device '{deviceName}' is disabled. Contact your administrator.");

    public static AppError DeviceSecretInvalid() =>
        new(ErrorCodes.DeviceSecretInvalid, "This terminal could not prove who it is. Ask an administrator to reset the terminal in Devices, then sign in again.");

    public static AppError DeviceNotEnrolled() =>
        new(ErrorCodes.DeviceNotEnrolled, "This terminal is not registered. An administrator must sign in on it once to register it.");

    public static AppError Forbidden(string message = "You do not have permission to perform this action.") =>
        new(ErrorCodes.Forbidden, message);

    public static AppError Duplicate(string message) => new(ErrorCodes.Duplicate, message);

    public static AppError Concurrency(string entity, object? current = null) =>
        new(ErrorCodes.ConcurrencyConflict, $"This {entity} was changed by another user or terminal. The latest data has been loaded.")
        {
            Data = current,
        };

    public static AppError BusinessRule(string message) => new(ErrorCodes.BusinessRule, message);

    public static AppError InvalidState(string message, object? current = null) =>
        new(ErrorCodes.InvalidStateTransition, message) { Data = current };

    public static AppError OrderLocked(string message, object? current = null) =>
        new(ErrorCodes.OrderLocked, message) { Data = current };

    // AO3: the three ways an append can be refused because of the bill. Data is the AppendConflictDto naming the reason, so the client keeps its cart.
    public static AppError WithdrawBillFirst(int orderNumber, object? current = null) =>
        new(ErrorCodes.WithdrawBillFirst, $"The bill for order {orderNumber} was requested. Withdraw the bill request first, then add the items.") { Data = current };

    public static AppError InvoiceFinalized(int orderNumber, object? current = null) =>
        new(ErrorCodes.InvoiceFinalized, $"The invoice for order {orderNumber} is already issued. A manager must reopen the bill before items can be added.") { Data = current };

    public static AppError OrderPaid(int orderNumber, object? current = null) =>
        new(ErrorCodes.OrderPaid, $"Order {orderNumber} is paid or part paid and stays as it is. Add the items as a supplemental order.") { Data = current };

    public static AppError BillClaimed(string holder, object? current = null) =>
        new(ErrorCodes.BillClaimed, $"This bill is being handled by {holder}.") { Data = current };

    public static AppError ApprovalRequired(string action) =>
        new(ErrorCodes.ApprovalRequired, $"A manager must approve {action}.");

    public static AppError ApprovalInvalid() =>
        new(ErrorCodes.ApprovalInvalid, "The approval was not accepted: check the manager's username and password.");

    public static AppError ShiftRequired() =>
        new(ErrorCodes.ShiftRequired, "No cash shift is open on this terminal. Open a shift before taking or refunding cash.");

    public static AppError ShiftBelongsToOtherCashier(string cashier) =>
        new(ErrorCodes.ShiftBelongsToOtherCashier, $"The open shift on this terminal belongs to {cashier}. Hand it over or open your own shift before taking money.");

    public static AppError ShiftAlreadyOpen(string message, object? current = null) =>
        new(ErrorCodes.ShiftAlreadyOpen, message) { Data = current };

    public static AppError PeriodClosed(string period) =>
        new(ErrorCodes.PeriodClosed, $"{period} is closed for GST. Record the correction in the open period, or ask an administrator to reopen {period} from Period Close.");

    public static AppError DayClosed(DateOnly day) =>
        new(ErrorCodes.DayClosed, $"Business day {day:dd-MM-yyyy} is closed. A manager can reopen it from Day End.");

    public static AppError VarianceApprovalRequired(decimal variance, decimal limit) =>
        new(ErrorCodes.VarianceApprovalRequired,
            $"The count is {(variance < 0 ? "short" : "over")} by {Math.Abs(variance):0.00}, more than the {limit:0.00} a cashier may close with. A manager must approve it.");

    // Somebody else got these chairs first (TC5, FLR-022). Names them (T01-C3) so the client can keep the cart and ask for another.
    public static AppError ChairConflict(ChairConflictDto conflict) =>
        new(ErrorCodes.ChairConflict, conflict.ChairLabels.Count == 1
            ? $"Chair {conflict.ChairLabels[0]} was just taken. Pick another."
            : $"Chairs {string.Join(", ", conflict.ChairLabels)} were just taken. Pick other chairs.")
        {
            Data = conflict,
        };

    public static AppError NotEnoughChairs(string tableCode, int free, int requested) =>
        new(ErrorCodes.NotEnoughChairs, $"Table {tableCode} has only {free} free chair{(free == 1 ? "" : "s")} for {requested} guest{(requested == 1 ? "" : "s")}. Choose the chairs yourself, or merge another table.");

    public static AppError TableNotAvailable(string tableCode, object? current = null) =>
        new(ErrorCodes.TableNotAvailable, $"Table {tableCode} is no longer available. The latest status has been loaded.")
        {
            Data = current,
        };
}
