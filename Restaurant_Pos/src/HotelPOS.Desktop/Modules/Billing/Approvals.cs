using System.Globalization;
using HotelPOS.Contracts.Auth;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Ui;

namespace HotelPOS.Desktop.Modules.Billing;

public static class Approvals
{
    // Tries without approval first: a manager approves their own actions, and many discounts need none.
    // The manager's password goes only to POST /api/auth/approval; the action itself carries the 2-minute,
    // single-use token, so a retried or logged business request never contains the password.
    public static async Task<ApiResult<T>> WithApprovalAsync<T>(
        IDialogService dialogs,
        IBillingApi billingApi,
        string actionType,
        string action,
        Func<ManagerApprovalDto?, Task<ApiResult<T>>> call,
        int? entityId = null)
    {
        var result = await call(null);
        var message = $"A manager must approve {action}.";
        while (IsApprovalError(result))
        {
            var credentials = await dialogs.RequestApprovalAsync("Manager approval", message);
            if (credentials is null)
            {
                return result;
            }

            var token = await billingApi.RequestApprovalTokenAsync(new ApprovalTokenRequest
            {
                ApproverUsername = credentials.ApproverUsername ?? string.Empty,
                ApproverPassword = credentials.ApproverPassword ?? string.Empty,
                ActionType = actionType,
                EntityId = entityId, // SEC-006: the token is good for this bill only
            });
            if (!token.Success)
            {
                if (token.IsConnectionFailure || !IsCredentialProblem(token))
                {
                    return ApiResult<T>.Fail(token.ErrorCode ?? ErrorCodes.ServerError, token.Message, token.StatusCode);
                }

                message = token.HasError(ErrorCodes.AccountLocked)
                    ? "That manager account is locked after too many wrong passwords. Ask another manager."
                    : token.HasError(ErrorCodes.RateLimited)
                        ? "Too many attempts. Wait a minute and try again."
                        : "That approval was not accepted. Check the manager's username and password.";
                continue;
            }

            result = await call(new ManagerApprovalDto { ApprovalToken = token.Data!.Token });
            message = "That approval was not accepted for this action. Ask a manager who may approve it.";
        }

        return result;
    }

    private static bool IsCredentialProblem<T>(ApiResult<T> result) =>
        result.HasError(ErrorCodes.ApprovalInvalid) || result.HasError(ErrorCodes.ApprovalRequired)
        || result.HasError(ErrorCodes.AccountLocked) || result.HasError(ErrorCodes.RateLimited)
        || result.HasError(ErrorCodes.ValidationError);

    public static bool IsApprovalError<T>(ApiResult<T> result) =>
        result.HasError(ErrorCodes.ApprovalRequired) || result.HasError(ErrorCodes.ApprovalInvalid)
        || result.HasError(ErrorCodes.VarianceApprovalRequired);
}

public static class Money
{
    /// <summary>
    /// Money for a cashier to read: the rupee sign and Indian grouping, same as the dashboard ("₹1,134.00", "₹48,230.00",
    /// "-₹27.00", "₹0.00"). Display only: an editable amount box takes <see cref="Plain"/>, and printed receipts, KOTs,
    /// invoices, report cells and exports keep their own formats.
    /// </summary>
    public static string Format(decimal amount) => Common.Rupees.Format(amount);

    /// <summary>A plain number with no currency sign ("1,134.00") for text a cashier edits: amount to pay, tendered, report cells.</summary>
    public static string Plain(decimal amount) => amount.ToString("N2", CultureInfo.CurrentCulture);

    // What a cashier may paste from a screen: "₹1,134.00", "Rs. 150", "INR 150", "-₹27.00" or "−₹27.00". The sign stays; the currency goes.
    private static string StripCurrency(string text)
    {
        var s = text.Trim().Replace('−', '-').Replace("₹", string.Empty, StringComparison.Ordinal);
        var negative = s.StartsWith('-');
        s = s.TrimStart('-').TrimStart();
        foreach (var prefix in new[] { "Rs.", "Rs", "INR" })
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                s = s[prefix.Length..];
                break;
            }
        }

        s = s.Trim();
        return negative ? "-" + s.TrimStart('-') : s;
    }

    // Short Indian form for chart labels: 950, 48.2K, 1.4L (lakh), 2.1Cr (crore).
    public static string Compact(decimal amount) => Math.Abs(amount) switch
    {
        >= 1_00_00_000m => (amount / 1_00_00_000m).ToString("0.#", CultureInfo.CurrentCulture) + "Cr",
        >= 1_00_000m => (amount / 1_00_000m).ToString("0.#", CultureInfo.CurrentCulture) + "L",
        >= 1_000m => (amount / 1_000m).ToString("0.#", CultureInfo.CurrentCulture) + "K",
        _ => amount.ToString("0", CultureInfo.CurrentCulture),
    };

    /// <summary>
    /// Phase 14 leftover: a count box that accepts what a cashier actually types, whatever the Windows region: "1250", "1,250.50", "1.250,50",
    /// "1250,5" and a leading currency sign or "Rs". The last separator is the decimal one when both appear; a single separator followed by one
    /// or two digits is a decimal separator, anything else groups thousands. More than two decimals are refused (money has paise, not more).
    /// </summary>
    public static bool TryParseTolerant(string? text, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        text = StripCurrency(text);
        var cleaned = new string(text.Where(c => char.IsDigit(c) || c is '.' or ',' or '-').ToArray());
        if (cleaned.Length == 0 || cleaned.Count(c => c == '-') > 1 || (cleaned.Contains('-') && cleaned[0] != '-'))
        {
            return false;
        }

        var lastDot = cleaned.LastIndexOf('.');
        var lastComma = cleaned.LastIndexOf(',');
        char? decimalSeparator = null;
        if (lastDot >= 0 && lastComma >= 0)
        {
            decimalSeparator = lastDot > lastComma ? '.' : ',';
        }
        else if (lastDot >= 0 || lastComma >= 0)
        {
            var separator = lastDot >= 0 ? '.' : ',';
            var last = Math.Max(lastDot, lastComma);
            var digitsAfter = cleaned.Length - last - 1;
            var occurrences = cleaned.Count(c => c == separator);
            if (occurrences == 1 && digitsAfter is >= 1 and <= 2)
            {
                decimalSeparator = separator;
            }
            else if (occurrences > 1 || digitsAfter != 3)
            {
                // "12,5" is read above; "1,250" is a thousand group; "1,2500" or a trailing separator is not a number.
                if (occurrences == 1 && digitsAfter != 3)
                {
                    return false;
                }
            }
        }

        var normalised = new System.Text.StringBuilder();
        for (var i = 0; i < cleaned.Length; i++)
        {
            var c = cleaned[i];
            if (c is '.' or ',')
            {
                if (decimalSeparator is { } d && c == d && i == (d == '.' ? lastDot : lastComma))
                {
                    normalised.Append('.');
                }

                continue;
            }

            normalised.Append(c);
        }

        if (!decimal.TryParse(normalised.ToString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount))
        {
            return false;
        }

        return decimal.Round(amount, 2) == amount;
    }


    // Accepts the plain number a box holds ("1,134.00") and the ₹ form the screens show ("₹1,134.00", "-₹27.00"), so a paste never breaks.
    public static bool TryParse(string? text, out decimal amount) =>
        decimal.TryParse(text is null ? null : StripCurrency(text), NumberStyles.Number, CultureInfo.CurrentCulture, out amount)
        && decimal.Round(amount, 2) == amount;
}
