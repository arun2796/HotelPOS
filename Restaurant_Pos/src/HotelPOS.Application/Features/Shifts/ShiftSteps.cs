using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Billing;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Cash;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Security;
using HotelPOS.Domain.Cash;
using HotelPOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Shifts;

internal sealed record ShiftAttribution(int? ShiftId, int? OnBehalfOfCashierId, int? NoShiftApprovedBy);

// Loading, locking, counting and projection steps shared by the shift commands and queries.
internal sealed class ShiftSteps
{
    private readonly IAppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly ManagerApprovals _approvals;
    private readonly IShiftLocks _locks;

    public ShiftSteps(IAppDbContext db, ICurrentUser currentUser, IClock clock, ManagerApprovals approvals, IShiftLocks locks)
    {
        _db = db;
        _locks = locks;
        _currentUser = currentUser;
        _clock = clock;
        _approvals = approvals;
    }

    public int UserId => _currentUser.UserId ?? throw new InvalidOperationException("Shifts require a signed-in user.");

    public bool IsManager => _currentUser.HasPermission(Permissions.ShiftManage);

    // A cashier works the drawer of the terminal they are signed in on; managers may act on any terminal's shift.
    public AppError? CheckAccess(CashShift shift) =>
        IsManager || shift.DeviceId == _currentUser.DeviceId ? null : AppErrors.Forbidden("This shift belongs to another terminal.");

    public bool HidesExpected(CashShift shift) => shift.BlindCount && shift.IsOpen && !IsManager;

    // Takes the row lock first and reads afterwards, so the figures include every payment that committed before it.
    public async Task<CashShift?> LockAsync(int id, CancellationToken cancellationToken) =>
        await _locks.LockForUpdateAsync(id, cancellationToken) ? await LoadAsync(id, cancellationToken) : null;

    public Task<CashShift?> LoadAsync(int id, CancellationToken cancellationToken) =>
        _db.CashShifts.Include(s => s.Counts).Include(s => s.Movements).FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    // The open shift of a terminal, share-locked so a close of that shift waits until this payment has committed (and a
    // payment that waited for a close no longer finds the shift open).
    public Task<int?> LockOpenShiftOfDeviceAsync(Guid deviceId, CancellationToken cancellationToken) =>
        _locks.LockOpenShiftOfDeviceAsync(deviceId, cancellationToken);

    // Which shift takes this payment or refund (BD-06, BD-07, SHF-002, SHF-003): the open shift of the signed-in cashier on this
    // terminal. A manager (shift.manage) or a shared drawer may use the terminal's shift of another cashier, recorded as "on
    // behalf of". With no usable shift the answer is an error, unless the caller asked to go without one and a manager approved
    // it (the audit row records the exception). `needsShift` is false for a non-cash payment while Cash.RequireShiftForNonCash is off.
    public async Task<Result<ShiftAttribution>> AttributeAsync(bool needsShift, bool withoutShift, ManagerApprovalDto? approval, CancellationToken cancellationToken)
    {
        var shared = await _db.BoolSettingAsync(SettingKeys.CashSharedDrawer, false, cancellationToken);
        AppError? problem = null;
        if (_currentUser.DeviceId is { } deviceId)
        {
            var open = await _locks.LockOpenShiftsOfDeviceAsync(deviceId, cancellationToken);
            if (open.FirstOrDefault(s => s.CashierUserId == UserId) is { } own)
            {
                return new ShiftAttribution(own.Id, null, null);
            }

            if (open.Count > 0)
            {
                if (shared || IsManager)
                {
                    return new ShiftAttribution(open[0].Id, open[0].CashierUserId, null);
                }

                if (needsShift)
                {
                    var owner = await _db.Users.AsNoTracking().Where(u => u.Id == open[0].CashierUserId).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);
                    problem = AppErrors.ShiftBelongsToOtherCashier(owner ?? "another cashier");
                }
            }
        }

        if (!needsShift)
        {
            return new ShiftAttribution(null, null, null);
        }

        if (!withoutShift)
        {
            return problem ?? AppErrors.ShiftRequired();
        }

        var approved = await _approvals.ApproveAsync(approval, ApprovalActions.NoShift, "taking money without an open shift", cancellationToken);
        return approved.IsSuccess ? new ShiftAttribution(null, null, approved.Value) : approved.Error!;
    }

    // Terminals register at login, so the name is normally there; a shift keeps its device id even if it is not.
    public async Task<string> DeviceNameAsync(Guid deviceId, CancellationToken cancellationToken) =>
        await _db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => d.Name).FirstOrDefaultAsync(cancellationToken)
            ?? UnknownDevice(deviceId);

    public static string UnknownDevice(Guid deviceId) => "terminal " + deviceId.ToString("N")[..6];

    // The terminal on which the user holds an open shift, if any.
    public async Task<string?> OpenShiftDeviceOfAsync(int userId, CancellationToken cancellationToken)
    {
        var deviceId = await _db.CashShifts.AsNoTracking()
            .Where(s => s.CashierUserId == userId && s.Status == CashShiftStatus.Open)
            .Select(s => (Guid?)s.DeviceId)
            .FirstOrDefaultAsync(cancellationToken);
        return deviceId is { } id ? await DeviceNameAsync(id, cancellationToken) : null;
    }

    // Turns the counted quantities into counts at the denominations' current values; every active note may be counted.
    public async Task<Result<IReadOnlyList<DenominationCount>>> CountsAsync(IReadOnlyList<DenominationCountDto> input, CancellationToken cancellationToken)
    {
        var ids = input.Select(c => c.DenominationId).ToList();
        var denominations = await _db.Denominations.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, cancellationToken);
        var counts = new List<DenominationCount>();
        foreach (var item in input)
        {
            if (!denominations.TryGetValue(item.DenominationId, out var denomination) || (!denomination.IsActive && item.Quantity > 0))
            {
                return AppErrors.Validation("counts", "The count uses a note or coin that is not in use. Reload the denominations.");
            }

            counts.Add(new DenominationCount(denomination.Id, denomination.Value, item.Quantity));
        }

        return counts;
    }

    public async Task<CashBreakdown> BreakdownAsync(CashShift shift, CancellationToken cancellationToken)
    {
        // "Refunded" payments were still taken (their refund rows are negative); only a voided one never counted (SHF-001).
        // Since Phase 10 every method carries its shift id, so only the cash method belongs in the drawer (SHF-003).
        var cashMethodIds = await _db.PaymentMethods.AsNoTracking().Where(m => m.Code == PaymentMethodCodes.Cash).Select(m => m.Id).ToListAsync(cancellationToken);
        var payments = await _db.Payments.AsNoTracking()
            .Where(p => p.CashShiftId == shift.Id && p.Status != PaymentRecordStatus.Voided && cashMethodIds.Contains(p.PaymentMethodId))
            .Select(p => p.Amount)
            .ToListAsync(cancellationToken);
        return ExpectedCash.Of(shift.FloatAmount, payments, shift.Movements);
    }

    public async Task<(decimal NetUpi, decimal NetCard)> NonCashNetAsync(CashShift shift, CancellationToken cancellationToken)
    {
        var map = await ShiftPaymentsByShiftAsync(new[] { shift }, cancellationToken);
        var rows = map.GetValueOrDefault(shift.Id) ?? Array.Empty<ShiftPaymentRowDto>();
        return (
            rows.Where(r => r.MethodCode == PaymentMethodCodes.Upi).Sum(r => r.Net),
            rows.Where(r => r.MethodCode == PaymentMethodCodes.Card).Sum(r => r.Net));
    }

    // Null when no approval is needed; the approver otherwise (a manager approves their own count).
    public async Task<Result<int?>> VarianceApprovalAsync(decimal variance, ManagerApprovalDto? approval, CancellationToken cancellationToken)
    {
        var limit = await _db.DecimalSettingAsync(SettingKeys.CashVarianceApprovalLimit, 100m, cancellationToken);
        if (variance == 0 || Math.Abs(variance) <= limit)
        {
            return (int?)null;
        }

        if (IsManager)
        {
            return UserId;
        }

        if (approval is null)
        {
            return AppErrors.VarianceApprovalRequired(variance, limit);
        }

        var approved = await _approvals.ApproveAsync(approval, ApprovalActions.CashVariance, "the cash variance", cancellationToken);
        return approved.IsSuccess ? approved.Value : approved.Error!;
    }

    public async Task<CashShiftDto> ToDtoAsync(CashShift shift, CancellationToken cancellationToken)
    {
        decimal? expected = shift.IsOpen ? (await BreakdownAsync(shift, cancellationToken)).Expected : shift.ExpectedCash;
        return (await ToDtosAsync(new[] { (shift, expected) }, cancellationToken))[0];
    }

    public async Task<IReadOnlyList<CashShiftDto>> ToDtosAsync(IReadOnlyList<(CashShift Shift, decimal? Expected)> shifts, CancellationToken cancellationToken)
    {
        var userIds = shifts.SelectMany(s => new[] { s.Shift.CashierUserId, s.Shift.OpenedBy, s.Shift.ClosedBy ?? 0, s.Shift.VarianceApprovedBy ?? 0 })
            .Where(id => id != 0).Distinct().ToList();
        var deviceIds = shifts.Select(s => s.Shift.DeviceId).Distinct().ToList();
        var users = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var devices = await _db.Devices.AsNoTracking().Where(d => deviceIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        var paymentRowsByShift = await ShiftPaymentsByShiftAsync(shifts.Select(s => s.Shift).ToList(), cancellationToken);
        string? Name(int? id) => id is { } u ? users.GetValueOrDefault(u) : null;

        return shifts.Select(item =>
        {
            var shift = item.Shift;

            // A closed shift shows the figures it closed with, not a recount (SHF-004).
            if (!shift.IsOpen && ReadSnapshot(shift) is { } snapshot)
            {
                return PatchShift(snapshot.Shift, shift);
            }

            var hidden = HidesExpected(shift);
            var rows = paymentRowsByShift.GetValueOrDefault(shift.Id) ?? Array.Empty<ShiftPaymentRowDto>();
            var visibleRows = hidden ? rows.Where(r => !r.IsCash).ToList() : rows;
            var cashCol = visibleRows.Where(r => r.IsCash).Sum(r => r.Amount);
            var cashRef = visibleRows.Where(r => r.IsCash).Sum(r => r.RefundAmount);
            var upiCol = visibleRows.Where(r => !r.IsCash && r.MethodCode == PaymentMethodCodes.Upi).Sum(r => r.Amount);
            var upiRef = visibleRows.Where(r => !r.IsCash && r.MethodCode == PaymentMethodCodes.Upi).Sum(r => r.RefundAmount);
            var cardCol = visibleRows.Where(r => !r.IsCash && r.MethodCode == PaymentMethodCodes.Card).Sum(r => r.Amount);
            var cardRef = visibleRows.Where(r => !r.IsCash && r.MethodCode == PaymentMethodCodes.Card).Sum(r => r.RefundAmount);
            var otherCol = visibleRows.Where(r => !r.IsCash && r.MethodCode != PaymentMethodCodes.Upi && r.MethodCode != PaymentMethodCodes.Card).Sum(r => r.Amount);
            var otherRef = visibleRows.Where(r => !r.IsCash && r.MethodCode != PaymentMethodCodes.Upi && r.MethodCode != PaymentMethodCodes.Card).Sum(r => r.RefundAmount);
            var payIns = shift.Movements.Where(m => m.Type == CashMovementType.PayIn).Sum(m => m.Amount);
            var payOuts = shift.Movements.Where(m => m.Type == CashMovementType.PayOut).Sum(m => m.Amount);
            var tillVouchers = shift.Movements.Where(m => m.Type == CashMovementType.TillVoucher).Sum(m => m.Amount);
            var totalCol = cashCol + upiCol + cardCol + otherCol;
            var totalRef = cashRef + upiRef + cardRef + otherRef;

            return new CashShiftDto
            {
                Id = shift.Id,
                DeviceId = shift.DeviceId,
                DeviceName = devices.GetValueOrDefault(shift.DeviceId) ?? UnknownDevice(shift.DeviceId),
                BusinessDay = shift.BusinessDay,
                CashierUserId = shift.CashierUserId,
                CashierName = Name(shift.CashierUserId) ?? string.Empty,
                Status = shift.Status,
                OpenedAtUtc = shift.OpenedAt,
                OpenedByName = Name(shift.OpenedBy) ?? string.Empty,
                FloatAmount = shift.FloatAmount,
                ClosedAtUtc = shift.ClosedAt,
                ClosedByName = Name(shift.ClosedBy),
                ExpectedCash = hidden ? null : item.Expected,
                CountedCash = shift.CountedCash,
                Variance = shift.Variance,
                VarianceReason = shift.VarianceReason,
                VarianceApprovedByName = Name(shift.VarianceApprovedBy),
                BlindCount = shift.BlindCount,
                HandedOverToShiftId = shift.HandedOverToShiftId,
                ForcedReason = shift.ForcedReason,
                CashCollections = cashCol,
                CashRefunds = cashRef,
                NetCash = cashCol - cashRef,
                UpiCollections = upiCol,
                UpiRefunds = upiRef,
                NetUpi = upiCol - upiRef,
                CardCollections = cardCol,
                CardRefunds = cardRef,
                NetCard = cardCol - cardRef,
                OtherCollections = otherCol,
                OtherRefunds = otherRef,
                NetOther = otherCol - otherRef,
                TotalCollections = totalCol,
                TotalRefunds = totalRef,
                NetTotalCollections = totalCol - totalRef,
                PayIns = payIns,
                PayOuts = payOuts,
                TillVouchers = tillVouchers,
                UpiReconciledAmount = shift.UpiReconciledAmount,
                CardReconciledAmount = shift.CardReconciledAmount,
                UpiVariance = shift.UpiVariance,
                CardVariance = shift.CardVariance,
                RowVersion = RowVersions.Encode(shift.RowVersion),
            };
        }).ToList();
    }

    // The X report while the shift is open, the Z report once it is closed. Card and UPI rows are the terminal's
    // completed payments during the shift; cash rows are the completed payments recorded in the shift.
    public async Task<ShiftReportDto> ReportAsync(CashShift shift, CancellationToken cancellationToken)
    {
        if (!shift.IsOpen && ReadSnapshot(shift) is { } snapshot)
        {
            return snapshot with { Shift = PatchShift(snapshot.Shift, shift), FromSnapshot = true };
        }

        return await BuildReportAsync(shift, cancellationToken);
    }

    private async Task<ShiftReportDto> BuildReportAsync(CashShift shift, CancellationToken cancellationToken)
    {
        var breakdown = await BreakdownAsync(shift, cancellationToken);
        var dto = await ToDtoAsync(shift, cancellationToken);
        var hidden = HidesExpected(shift);
        var allRows = (await ShiftPaymentsByShiftAsync(new[] { shift }, cancellationToken))
            .GetValueOrDefault(shift.Id) ?? Array.Empty<ShiftPaymentRowDto>();
        var rows = allRows.Where(r => !(hidden && r.IsCash)).ToList();

        var movementUsers = shift.Movements.SelectMany(m => new[] { m.CreatedBy ?? 0, m.ApprovedBy ?? 0 }).Where(id => id != 0).Distinct().ToList();
        var names = await _db.Users.AsNoTracking().Where(u => movementUsers.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        var denominations = await _db.Denominations.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Label, cancellationToken);

        return new ShiftReportDto
        {
            Shift = dto,
            IsFinal = !shift.IsOpen,
            GeneratedAtUtc = _clock.UtcNow,
            RestaurantName = await _db.SettingAsync(SettingKeys.RestaurantName, cancellationToken) ?? string.Empty,
            CurrencySymbol = await _db.SettingAsync(SettingKeys.CurrencySymbol, cancellationToken) ?? string.Empty,
            FloatAmount = shift.FloatAmount,
            CashSales = hidden ? 0m : breakdown.CashSales,
            CashRefunds = hidden ? 0m : breakdown.CashRefunds,
            PayIns = breakdown.PayIns,
            PayOuts = breakdown.PayOuts,
            TillVouchers = breakdown.TillVouchers,
            CashHidden = hidden,
            ExpectedCash = hidden ? null : shift.IsOpen ? breakdown.Expected : shift.ExpectedCash,
            CountedCash = shift.CountedCash,
            Variance = shift.Variance,
            TotalCollections = rows.Sum(r => r.Amount),
            TotalRefunds = rows.Sum(r => r.RefundAmount),
            NetCollections = rows.Sum(r => r.Net),
            UpiReconciledAmount = shift.UpiReconciledAmount,
            CardReconciledAmount = shift.CardReconciledAmount,
            UpiVariance = shift.UpiVariance,
            CardVariance = shift.CardVariance,
            Payments = rows,
            Movements = shift.Movements.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).Select(m => new CashMovementDto
            {
                Id = m.Id,
                ShiftId = shift.Id,
                Type = m.Type,
                Amount = m.Amount,
                Reason = m.Reason,
                ApprovedByName = m.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null,
                CreatedAtUtc = m.CreatedAt,
                CreatedByName = m.CreatedBy is { } c ? names.GetValueOrDefault(c) ?? string.Empty : string.Empty,
            }).ToList(),
            OpeningCount = Counted(shift, CashCountPhase.Open, denominations),
            ClosingCount = Counted(shift, CashCountPhase.Close, denominations),
            MethodReconciliations = await MethodReconciliationsAsync(shift, cancellationToken),
            Adjustments = await AdjustmentsAsync(shift, cancellationToken),
            Warnings = await WarningsAsync(shift, cancellationToken),
        };
    }

    // ---- Phase 10: Z snapshot (SHF-004), adjustments (SHF-007), per-method reconciliation (PAY-005), warnings (SHF-008) ----

    private static readonly System.Text.Json.JsonSerializerOptions SnapshotOptions = new(System.Text.Json.JsonSerializerDefaults.Web);

    private static ShiftReportDto? ReadSnapshot(CashShift shift)
    {
        if (string.IsNullOrWhiteSpace(shift.ClosingSnapshotJson))
        {
            return null;
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<ShiftReportDto>(shift.ClosingSnapshotJson, SnapshotOptions);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // What may legitimately differ from the snapshot: the version token and the link to the next shift of a handover.
    private static CashShiftDto PatchShift(CashShiftDto stored, CashShift shift) => stored with
    {
        Status = shift.Status,
        HandedOverToShiftId = shift.HandedOverToShiftId,
        RowVersion = RowVersions.Encode(shift.RowVersion),
    };

    // Called by close, hand-over and force-close once the shift has been counted in memory and before it is saved: stores the
    // per-method counts, posts the variance as an adjustment and freezes the Z report.
    public async Task FinishCountAsync(
        CashShift shift,
        IReadOnlyList<MethodReconciliationDto> reconciliations,
        decimal variance,
        string? reason,
        int? approvedBy,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var counts = await BuildMethodCountsAsync(shift, reconciliations, cancellationToken);
        foreach (var count in counts)
        {
            _db.CashShiftMethodCounts.Add(count);
        }

        CashAdjustment? adjustment = null;
        if (variance != 0)
        {
            adjustment = new CashAdjustment(shift.Id, variance, reason ?? shift.ForcedReason ?? "Variance at close", approvedBy, now);
            _db.CashAdjustments.Add(adjustment);
        }

        var live = await BuildReportAsync(shift, cancellationToken);
        var names = await _db.PaymentMethods.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var frozen = live with
        {
            IsFinal = true,
            MethodReconciliations = counts.Select(c => new ShiftMethodReconciliationDto
            {
                PaymentMethodId = c.PaymentMethodId,
                Method = names.GetValueOrDefault(c.PaymentMethodId, string.Empty),
                Expected = c.Expected,
                Counted = c.Counted,
                Variance = c.Variance,
            }).ToList(),
            Adjustments = live.Adjustments.Concat(adjustment is null ? Array.Empty<CashAdjustmentDto>() : new[]
            {
                new CashAdjustmentDto { ShiftId = shift.Id, Amount = adjustment.Amount, Reason = adjustment.Reason, AtUtc = now },
            }).ToList(),
        };
        shift.SetClosingSnapshot(System.Text.Json.JsonSerializer.Serialize(frozen, SnapshotOptions));
    }

    // A reopen keeps the first count as revision N and cancels its adjustment, so the adjustments of a shift always sum to its current variance.
    public async Task PreserveClosingAsync(CashShift shift, string reason, int? approvedBy, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        if (!string.IsNullOrWhiteSpace(shift.ClosingSnapshotJson))
        {
            _db.CashShiftRevisions.Add(new CashShiftRevision(shift.Id, shift.ReopenCount + 1, shift.ClosingSnapshotJson, reason, approvedBy, now));
        }

        var posted = await _db.CashAdjustments.Where(a => a.ShiftId == shift.Id).SumAsync(a => (decimal?)a.Amount, cancellationToken) ?? 0m;
        if (posted != 0)
        {
            _db.CashAdjustments.Add(new CashAdjustment(shift.Id, -posted, "Shift reopened: " + reason, approvedBy, now));
        }

        var old = await _db.CashShiftMethodCounts.Where(c => c.ShiftId == shift.Id).ToListAsync(cancellationToken);
        _db.CashShiftMethodCounts.RemoveRange(old);
    }

    private async Task<List<CashShiftMethodCount>> BuildMethodCountsAsync(CashShift shift, IReadOnlyList<MethodReconciliationDto> input, CancellationToken cancellationToken)
    {
        var rows = (await ShiftPaymentsByShiftAsync(new[] { shift }, cancellationToken)).GetValueOrDefault(shift.Id) ?? Array.Empty<ShiftPaymentRowDto>();
        var methods = await _db.PaymentMethods.AsNoTracking().ToDictionaryAsync(m => m.Id, cancellationToken);
        var counted = new Dictionary<int, decimal>();
        foreach (var item in input)
        {
            if (!methods.TryGetValue(item.PaymentMethodId, out var method) || method.IsCash || item.Amount < 0)
            {
                throw new DomainException("Reconcile only non-cash payment methods, with an amount of zero or more.", ErrorCodes.ValidationError);
            }

            counted[item.PaymentMethodId] = item.Amount;
        }

        // UPI and card keep their own fields (older clients); they become rows of the same table.
        foreach (var (code, amount) in new[] { (PaymentMethodCodes.Upi, shift.UpiReconciledAmount), (PaymentMethodCodes.Card, shift.CardReconciledAmount) })
        {
            var id = methods.Values.FirstOrDefault(m => m.Code == code)?.Id;
            if (id is { } methodId && amount is { } value && !counted.ContainsKey(methodId))
            {
                counted[methodId] = value;
            }
        }

        return counted.Select(c => new CashShiftMethodCount(
            shift.Id, c.Key, rows.FirstOrDefault(r => r.PaymentMethodId == c.Key)?.Net ?? 0m, c.Value)).ToList();
    }

    private async Task<IReadOnlyList<ShiftMethodReconciliationDto>> MethodReconciliationsAsync(CashShift shift, CancellationToken cancellationToken)
    {
        var names = await _db.PaymentMethods.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name, cancellationToken);
        var rows = await _db.CashShiftMethodCounts.AsNoTracking().Where(c => c.ShiftId == shift.Id).ToListAsync(cancellationToken);
        return rows.Select(c => new ShiftMethodReconciliationDto
        {
            PaymentMethodId = c.PaymentMethodId,
            Method = names.GetValueOrDefault(c.PaymentMethodId, string.Empty),
            Expected = c.Expected,
            Counted = c.Counted,
            Variance = c.Variance,
        }).ToList();
    }

    private async Task<IReadOnlyList<CashAdjustmentDto>> AdjustmentsAsync(CashShift shift, CancellationToken cancellationToken)
    {
        var rows = await _db.CashAdjustments.AsNoTracking().Where(a => a.ShiftId == shift.Id).OrderBy(a => a.At).ThenBy(a => a.Id).ToListAsync(cancellationToken);
        var userIds = rows.Select(a => a.ApprovedBy ?? 0).Where(id => id != 0).Distinct().ToList();
        var names = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);
        return rows.Select(a => new CashAdjustmentDto
        {
            Id = a.Id,
            ShiftId = a.ShiftId,
            Amount = a.Amount,
            Reason = a.Reason,
            ApprovedByName = a.ApprovedBy is { } by ? names.GetValueOrDefault(by) : null,
            AtUtc = a.At,
        }).ToList();
    }

    // Bills the cashier is still handling when the drawer is counted: held by this terminal, or part-paid with this shift's money.
    // Only a warning (SHF-008): the count may go on.
    private async Task<IReadOnlyList<ShiftWarningDto>> WarningsAsync(CashShift shift, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var held = await _db.Bills.AsNoTracking()
            .Where(b => (b.Status == BillStatus.Open || b.Status == BillStatus.Finalized)
                && b.ClaimedByDeviceId == shift.DeviceId && b.ClaimExpiresAt > now)
            .Select(b => new { b.Id, b.InvoiceNumber, b.BillNumber })
            .ToListAsync(cancellationToken);
        var partial = await _db.Bills.AsNoTracking()
            .Where(b => b.Status == BillStatus.Finalized && b.PaidAmount > 0 && b.Payments.Any(p => p.CashShiftId == shift.Id))
            .Select(b => new { b.Id, b.InvoiceNumber, b.BillNumber, Due = b.GrandTotal - b.PaidAmount })
            .ToListAsync(cancellationToken);
        return held.Select(b => new ShiftWarningDto
            {
                BillId = b.Id,
                InvoiceNumber = b.InvoiceNumber,
                Kind = "claimed",
                Message = $"Bill {b.BillNumber} is still open on this terminal.",
            })
            .Concat(partial.Select(b => new ShiftWarningDto
            {
                BillId = b.Id,
                InvoiceNumber = b.InvoiceNumber,
                Kind = "partially-paid",
                Message = $"Invoice {b.InvoiceNumber ?? b.BillNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)} is part-paid with this shift's money; {b.Due:0.00} is still due.",
            }))
            .ToList();
    }

    private async Task<Dictionary<int, IReadOnlyList<ShiftPaymentRowDto>>> ShiftPaymentsByShiftAsync(
        IReadOnlyList<CashShift> shifts,
        CancellationToken cancellationToken)
    {
        if (shifts.Count == 0)
        {
            return new Dictionary<int, IReadOnlyList<ShiftPaymentRowDto>>();
        }

        var now = _clock.UtcNow;
        var shiftIds = shifts.Select(s => s.Id).ToList();
        var deviceIds = shifts.Select(s => s.DeviceId).Distinct().ToList();
        var minOpened = shifts.Min(s => s.OpenedAt);
        var maxUntil = shifts.Max(s => s.ClosedAt ?? now);

        var methods = await _db.PaymentMethods.AsNoTracking().ToDictionaryAsync(m => m.Id, cancellationToken);
        // A payment without a shift id is matched to a shift by terminal and time only if it predates the Phase 10 cut-over (or none was set).
        var cutover = await AttributionCutoverAsync(cancellationToken);
        // Same rule as BreakdownAsync: every payment except a voided one, so a fully refunded sale keeps its refund row balanced.
        var payments = await _db.Payments.AsNoTracking()
            .Where(p => p.Status != PaymentRecordStatus.Voided
                && (shiftIds.Contains(p.CashShiftId ?? 0)
                    || (p.CashShiftId == null && p.DeviceId != null && deviceIds.Contains(p.DeviceId.Value) && p.PaidAt >= minOpened && p.PaidAt <= maxUntil && p.PaidAt < cutover)))
            .Select(p => new { p.CashShiftId, p.DeviceId, p.PaidAt, p.PaymentMethodId, p.Amount })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<int, IReadOnlyList<ShiftPaymentRowDto>>(shifts.Count);
        foreach (var shift in shifts)
        {
            var until = shift.ClosedAt ?? now;
            var matched = payments.Where(p =>
                p.CashShiftId == shift.Id
                || (p.CashShiftId == null && p.DeviceId == shift.DeviceId && p.PaidAt >= shift.OpenedAt && p.PaidAt <= until && p.PaidAt < cutover));

            result[shift.Id] = matched
                .GroupBy(p => p.PaymentMethodId)
                .Select(g =>
                {
                    var method = methods.GetValueOrDefault(g.Key);
                    var takes = g.Where(p => p.Amount > 0).ToList();
                    var refunds = g.Where(p => p.Amount < 0).ToList();
                    return new ShiftPaymentRowDto
                    {
                        PaymentMethodId = g.Key,
                        Method = method?.Name ?? string.Empty,
                        MethodCode = method?.Code ?? string.Empty,
                        IsCash = method?.IsCash ?? false,
                        Payments = takes.Count,
                        Amount = takes.Sum(p => p.Amount),
                        Refunds = refunds.Count,
                        RefundAmount = -refunds.Sum(p => p.Amount),
                        Net = g.Sum(p => p.Amount),
                    };
                })
                .OrderBy(r => r.IsCash ? 0 : 1).ThenBy(r => r.Method, StringComparer.Ordinal)
                .ToList();
        }

        return result;
    }

    internal async Task<DateTime> AttributionCutoverAsync(CancellationToken cancellationToken) =>
        DateTime.TryParse(await _db.SettingAsync(SettingKeys.CashAttributionCutoverUtc, cancellationToken), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : DateTime.MaxValue;

    private static IReadOnlyList<CountedDenominationDto> Counted(CashShift shift, CashCountPhase phase, IReadOnlyDictionary<int, string> labels) =>
        shift.Counts.Where(c => c.Phase == phase)
            .OrderByDescending(c => c.Value).ThenBy(c => c.DenominationId)
            .Select(c => new CountedDenominationDto
            {
                DenominationId = c.DenominationId,
                Label = labels.GetValueOrDefault(c.DenominationId) ?? c.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                Value = c.Value,
                Quantity = c.Quantity,
                Amount = c.Amount,
            })
            .ToList();
}
