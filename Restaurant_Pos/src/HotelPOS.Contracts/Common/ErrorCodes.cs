namespace HotelPOS.Contracts.Common;

public static class ErrorCodes
{
    public const string ValidationError = "VALIDATION_ERROR";
    public const string Unauthenticated = "UNAUTHENTICATED";
    public const string InvalidCredentials = "INVALID_CREDENTIALS";
    public const string Forbidden = "FORBIDDEN";
    public const string AccountLocked = "ACCOUNT_LOCKED";
    public const string AccountDisabled = "ACCOUNT_DISABLED";
    public const string DeviceDisabled = "DEVICE_DISABLED";
    // Phase 12 (SEC-001): the terminal presented no (or a wrong) device secret, or has none yet and may not enrol itself (401).
    public const string DeviceSecretInvalid = "DEVICE_SECRET_INVALID";
    public const string DeviceNotEnrolled = "DEVICE_NOT_ENROLLED";
    // 403 on every API call except /api/auth/* until the user replaces a password an administrator set.
    public const string PasswordChangeRequired = "PASSWORD_CHANGE_REQUIRED";
    public const string NotFound = "NOT_FOUND";
    public const string MethodNotAllowed = "METHOD_NOT_ALLOWED";
    public const string Duplicate = "DUPLICATE";
    public const string InvalidStateTransition = "INVALID_STATE_TRANSITION";
    public const string ConcurrencyConflict = "CONCURRENCY_CONFLICT";
    public const string TableNotAvailable = "TABLE_NOT_AVAILABLE";
    // A chair the caller asked for was taken first; the error data is a ChairConflictDto naming it (FLR-022).
    public const string ChairConflict = "CHAIR_CONFLICT";
    // A dine-in group asked for more guests than the table has free chairs (nothing was created).
    public const string NotEnoughChairs = "NOT_ENOUGH_CHAIRS";
    // Joined tables (Phase 5): the table the caller wants to add has guests, chairs in use or another group of its own.
    public const string TableHasOtherGuests = "TABLE_HAS_OTHER_GUESTS";
    // A table of the group already has an order of its own besides the group's one; the way out is "Combine orders".
    public const string TableGroupHasSeparateOrder = "TABLE_GROUP_HAS_SEPARATE_ORDER";
    // The table to join has a booking starting soon; a manager may override.
    public const string TableReservedSoon = "TABLE_RESERVED_SOON";
    // The order split no longer shares a bill equally (BD-28): that is done on the bill.
    public const string UseBillSplit = "USE_BILL_SPLIT";
    public const string OrderLocked = "ORDER_LOCKED";
    // Adding items (AO3): the bill was requested; withdraw the request first.
    public const string WithdrawBillFirst = "WITHDRAW_BILL_FIRST";
    // Adding items (AO3): the invoice is finalized; a manager must reopen the bill first.
    public const string InvoiceFinalized = "INVOICE_FINALIZED";
    // Adding items (AO3): the order is paid or part paid; add a supplemental order instead.
    public const string OrderPaid = "ORDER_PAID";
    public const string BillClaimed = "BILL_CLAIMED";
    public const string IdempotencyKeyReused = "IDEMPOTENCY_KEY_REUSED";
    public const string RequestInProgress = "REQUEST_IN_PROGRESS";
    public const string ApprovalRequired = "APPROVAL_REQUIRED";
    public const string ApprovalInvalid = "APPROVAL_INVALID";
    public const string PaymentExceedsBalance = "PAYMENT_EXCEEDS_BALANCE";
    public const string ShiftRequired = "SHIFT_REQUIRED";
    public const string ShiftAlreadyOpen = "SHIFT_ALREADY_OPEN";
    // Phase 10 (BD-06): the open shift on this terminal belongs to another cashier; hand it over or open your own.
    public const string PaymentNotReversible = "PAYMENT_NOT_REVERSIBLE";
    public const string ShiftBelongsToOtherCashier = "SHIFT_BELONGS_TO_OTHER_CASHIER";
    public const string DayClosed = "DAY_CLOSED";
    public const string PeriodClosed = "PERIOD_CLOSED";
    public const string LicenseTerminalLimit = "LICENSE_TERMINAL_LIMIT";
    public const string LicenseExpired = "LICENSE_EXPIRED";
    public const string LicenseInvalid = "LICENSE_INVALID";
    public const string ImportHasErrors = "IMPORT_HAS_ERRORS";
    public const string VarianceApprovalRequired = "VARIANCE_APPROVAL_REQUIRED";
    public const string BusinessRule = "BUSINESS_RULE";
    public const string RateLimited = "RATE_LIMITED";
    public const string ServerError = "SERVER_ERROR";

    public const string ConnectionUnavailable = "CONNECTION_UNAVAILABLE";
}
