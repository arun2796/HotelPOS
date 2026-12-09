using System.Globalization;
using HotelPOS.Application.Common;
using HotelPOS.Application.Common.Cqrs;
using HotelPOS.Application.Common.Interfaces;
using HotelPOS.Application.Common.Results;
using HotelPOS.Application.Features.Gst;
using HotelPOS.Application.Features.Floor;
using HotelPOS.Application.Features.Kitchen;
using HotelPOS.Contracts.Admin;
using HotelPOS.Contracts.Billing;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Domain.Billing;
using HotelPOS.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Application.Features.Billing;

// The common frame of the bill commands (load, claim, version check, approval, change, save) and the finalize and
// settle steps that several of them share. Bill, order, table and tickets change in the command's transaction;
// events are queued for after the commit.
internal sealed class BillWorkflow
{
    private readonly IAppDbContext _db;
    private readonly IAuditTrail _audit;
    private readonly IAfterCommit _afterCommit;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly IInvoiceNumberService _invoices;
    private readonly KitchenSync _kitchen;
    private readonly TableEvents _tableEvents;
    private readonly BillSteps _bills;
    private readonly BillEvents _events;
    private readonly TableMerges _merges;
    private readonly ChairLifecycle _chairs;

    public BillWorkflow(
        IAppDbContext db,
        IAuditTrail audit,
        IAfterCommit afterCommit,
        ICurrentUser currentUser,
        IClock clock,
        IInvoiceNumberService invoices,
        KitchenSync kitchen,
        TableEvents tableEvents,
        BillSteps bills,
        BillEvents events,
        TableMerges merges,
        ChairLifecycle chairs)
    {
        _merges = merges;
        _chairs = chairs;
        _db = db;
        _audit = audit;
        _afterCommit = afterCommit;
        _currentUser = currentUser;
        _clock = clock;
        _invoices = invoices;
        _kitchen = kitchen;
        _tableEvents = tableEvents;
        _bills = bills;
        _events = events;
    }

    // A finalize in this command's step leaves the bill without an invoice number; it is allocated just before the save.
    private Bill? _numberBill;
    private DateTime _numberNow;
    private readonly List<Action> _afterNumber = new();

    // Audit entries that quote the invoice number are queued while it is still to be allocated (kept in call order) and
    // added once it is known; with no allocation pending they are added at once.
    public void AuditWithInvoiceNumber(Action add)
    {
        if (_numberBill is null)
        {
            add();
        }
        else
        {
            _afterNumber.Add(add);
        }
    }

    private async Task AssignPendingInvoiceNumberAsync(CancellationToken cancellationToken)
    {
        var bill = _numberBill;
        if (bill is null)
        {
            return;
        }

        var number = await _invoices.NextAsync(_numberNow, cancellationToken);
        bill.AssignInvoiceNumber(number);
        _numberBill = null;
        foreach (var add in _afterNumber)
        {
            add();
        }

        _afterNumber.Clear();
    }

    // prepare runs before anything changes (approvals); step changes the bill and may return a business error.
    public async Task<Result<BillDetailDto>> RunAsync(
        int id,
        string? rowVersion,
        bool claim,
        Func<BillScope, Task<AppError?>>? prepare,
        Func<BillScope, Task<AppError?>> step,
        CancellationToken cancellationToken)
    {
        _numberBill = null;
        _afterNumber.Clear();

        // PX-BILLING (audit 3): the bill and its order are read in separate statements. Without the row lock another command on
        // this bill (a second counter's payment) could commit between them: the bill would still match the caller's row version
        // while the order was already Paid, and the step failed with "invalid state" instead of a clean conflict. With the lock
        // the second command waits, then reads the committed bill and gets CONCURRENCY_CONFLICT from the version check below.
        if (_db.Database.CurrentTransaction is not null)
        {
            await _db.LockBillAsync(id, cancellationToken);
            // Then its order (bill before order, never the other way): a payment and a kitchen handover of the last ticket run one after
            // the other, so whichever commits second sees the other's change and closes the order (UAT 2026-12-09 scenario I).
            if (await _db.Bills.Where(b => b.Id == id).Select(b => (int?)b.OrderId).FirstOrDefaultAsync(cancellationToken) is { } orderId)
            {
                await _db.LockOrderAsync(orderId, cancellationToken);
            }
        }

        var scope = await _bills.LoadAsync(id, cancellationToken);
        if (scope is null)
        {
            return AppErrors.NotFound("Bill", id);
        }

        var bill = scope.Bill;
        var now = _clock.UtcNow;
        if (claim && bill.IsPending && bill.IsHeldByOther(_bills.UserId, _currentUser.DeviceId, now))
        {
            return AppErrors.BillClaimed(await _bills.HolderAsync(bill, cancellationToken), await _bills.DetailAsync(id, cancellationToken));
        }

        if (rowVersion is not null && !RowVersions.Matches(bill.RowVersion, rowVersion))
        {
            return AppErrors.Concurrency("bill", await _bills.DetailAsync(id, cancellationToken));
        }

        if (prepare is not null && await prepare(scope) is { } rejected)
        {
            return rejected;
        }

        try
        {
            if (claim && bill.IsPending)
            {
                bill.Claim(_bills.UserId, _currentUser.DeviceId, now);
            }

            if (await step(scope) is { } error)
            {
                return error;
            }

            await _db.SaveChangesAsync(cancellationToken);

            // PERF-001: the counter row taken for the invoice number stays locked until the transaction commits, so the number is
            // taken after everything else the command does, including the read-back below (measured in 25: 13 statements ran
            // under the lock before, the read-back being 8 of them). Only the number is still missing from the read-back and is
            // put in afterwards. The row version (xmin) changes with the second save (tests failed with CONCURRENCY_CONFLICT
            // until the version was refreshed too), so it is put in as well.
            var detail = await _bills.GetAsync(id, cancellationToken);
            if (_numberBill is not null)
            {
                await AssignPendingInvoiceNumberAsync(cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                if (detail.IsSuccess)
                {
                    return detail.Value with { InvoiceNumber = bill.InvoiceNumber, RowVersion = RowVersions.Encode(bill.RowVersion) };
                }
            }

            return detail;
        }
        catch (DomainException ex)
        {
            return new AppError(ex.Code, ex.Message)
            {
                Data = ex.Code == ErrorCodes.InvalidStateTransition ? await _bills.DetailAsync(id, cancellationToken) : null,
            };
        }
        catch (DbUpdateConcurrencyException)
        {
            return AppErrors.Concurrency("bill", await _bills.DetailAsync(id, cancellationToken));
        }
    }

    public async Task FinalizeAsync(BillScope scope, CancellationToken cancellationToken)
    {
        var (bill, order) = (scope.Bill, scope.Order);
        if (bill.Status != BillStatus.Open)
        {
            throw new DomainException($"Bill {bill.BillNumber} is already {bill.Status}.", ErrorCodes.InvalidStateTransition);
        }

        var now = _clock.UtcNow;
        if (string.IsNullOrWhiteSpace(bill.SeatingLabelSnapshot))
        {
            var chairs = await _db.OrderChairs.AsNoTracking()
                .Where(oc => oc.OrderId == order.Id && oc.IsActive)
                .OrderBy(oc => oc.Chair!.Number)
                .Select(oc => oc.Chair!.Number)
                .ToListAsync(cancellationToken);
            bill.StampSeatingLabel(order.OrderType, scope.Table?.Code ?? bill.TableCode, order.BillLetter, chairs);
        }
        bill.FinalizeWithoutNumber(_bills.UserId, now);
        _numberBill = bill;
        _numberNow = now;
        bill.StampSeller(await SellerSnapshots.CaptureAsync(_db, cancellationToken));
        await GstSettings.StampAsync(_db, bill, cancellationToken);
        // The first part to be finalized bills the order; the other parts of a split bill find it already billed.
        if (order.Status == OrderStatus.BillRequested)
        {
            order.MarkBilled();
        }

        var (finalizedBillNumber, finalizedTotal, finalizedOrderNumber) = (bill.BillNumber, bill.GrandTotal, order.OrderNumber);
        AuditWithInvoiceNumber(() => _audit.Add(AuditActions.BillFinalized, nameof(Bill), bill.Id.ToString(CultureInfo.InvariantCulture),
            newValues: new { BillNumber = finalizedBillNumber, bill.InvoiceNumber, GrandTotal = finalizedTotal, OrderNumber = finalizedOrderNumber }));
        _afterCommit.Enqueue(() => _events.PublishOrderUpdatedAsync(order, OrderChangeTypes.Billed));
        if (bill.Status == BillStatus.Settled)
        {
            await SettleAsync(scope, cancellationToken);
        }
        else
        {
            _afterCommit.Enqueue(() => _events.PublishBillUpdatedAsync(bill, BillChangeTypes.Finalized));
        }
    }

    public async Task SettleAsync(BillScope scope, CancellationToken cancellationToken)
    {
        var (bill, order, table) = (scope.Bill, scope.Order, scope.Table);
        var now = _clock.UtcNow;

        // Freeze the seating label on the bill right before payment releases the order's chairs.
        var activeChairs = await _db.OrderChairs.AsNoTracking()
            .Where(oc => oc.OrderId == order.Id && oc.IsActive)
            .OrderBy(oc => oc.Chair!.Number)
            .Select(oc => oc.Chair!.Number)
            .ToListAsync(cancellationToken);
        bill.StampSeatingLabel(order.OrderType, table?.Code ?? bill.TableCode, order.BillLetter, activeChairs);

        // A split bill: this part is paid, but the table stays seated and the order stays billed until every other
        // part is settled too.
        var otherPartsPending = await _db.Bills.AnyAsync(b => b.OrderId == order.Id && b.Id != bill.Id
            && b.Status != BillStatus.Voided && b.Status != BillStatus.Settled, cancellationToken);
        if (otherPartsPending)
        {
            AuditWithInvoiceNumber(() => _audit.Add(AuditActions.BillSettled, nameof(Bill), bill.Id.ToString(CultureInfo.InvariantCulture), newValues: new
            {
                bill.InvoiceNumber,
                bill.GrandTotal,
                bill.PaidAmount,
                Payments = bill.Payments.Count,
                order.OrderNumber,
                Part = BillParts.Letter(bill.SplitIndex),
            }));
            _afterCommit.Enqueue(() => _events.PublishPaymentCompletedAsync(bill, order, table));
            _afterCommit.Enqueue(() => _events.PublishBillUpdatedAsync(bill, BillChangeTypes.PaymentReceived));
            return;
        }

        order.MarkPaid();
        // FPG-KITCHEN (owner decision BD-04b): payment NEVER confirms physical food collection. No ticket is touched here: New,
        // Preparing and Ready tickets all stay on the kitchen board and the pickup lists until a waiter confirms pickup or the
        // counter hands the food over; the order stays Paid until then, and KitchenSync completes it when the last ticket leaves.
        var tickets = await _kitchen.LoadTicketsAsync(order.Id, cancellationToken);
        if (await _kitchen.AutoCloseEnabledAsync(cancellationToken) && !tickets.Any(t => t.IsOpen))
        {
            order.Close(now);
        }

        await _chairs.MarkPaidAsync(order, table, _merges, cancellationToken);

        AuditWithInvoiceNumber(() => _audit.Add(AuditActions.BillSettled, nameof(Bill), bill.Id.ToString(CultureInfo.InvariantCulture), newValues: new
        {
            bill.InvoiceNumber,
            bill.GrandTotal,
            bill.PaidAmount,
            Payments = bill.Payments.Count,
            order.OrderNumber,
            OrderStatus = order.Status,
        }));

        _afterCommit.Enqueue(() => _events.PublishPaymentCompletedAsync(bill, order, table));
        if (table != null)
        {
            _afterCommit.Enqueue(() => _tableEvents.PublishStatusAsync(table));
        }
        _afterCommit.Enqueue(() => _events.PublishOrderUpdatedAsync(order, order.Status == OrderStatus.Completed ? OrderChangeTypes.Completed : OrderChangeTypes.Paid));
    }
}
