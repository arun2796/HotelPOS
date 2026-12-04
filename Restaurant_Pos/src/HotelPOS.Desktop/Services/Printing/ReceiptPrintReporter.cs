using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Desktop.Services.Printing;

/// <summary>
/// PAY-004: tells the server how the receipt of a payment ended, whatever started the print (automatic print after
/// payment, the Print receipt button, a reprint from Closed Bills, a retry of a failed job). Listens to the print queue's
/// outcome of Receipt jobs and posts Printed or Failed to <c>api/billing/payments/{id}/receipt-print</c>. It never prints,
/// never creates an invoice or a payment. A report that cannot be sent is logged and dropped (printing never waits for it).
/// <see cref="Reported"/> is raised on the UI thread so the open bill can refresh its "receipt not printed" banner.
/// </summary>
public sealed class ReceiptPrintReporter
{
    private readonly IBillingApi _billing;
    private readonly IUiDispatcher _ui;
    private readonly ILogger<ReceiptPrintReporter> _logger;

    public ReceiptPrintReporter(IPrintQueue queue, IBillingApi billing, IUiDispatcher ui, ILogger<ReceiptPrintReporter> logger)
    {
        _billing = billing;
        _ui = ui;
        _logger = logger;
        queue.Completed += OnCompleted;
    }

    /// <summary>Payment id and the status now stored on the server.</summary>
    public event Action<int, ReceiptPrintStatus>? Reported;

    private void OnCompleted(object? sender, PrintOutcome outcome)
    {
        if (outcome.Job.Type != PrintDocumentType.Receipt || outcome.Job.EntityId <= 0)
        {
            return;
        }

        _ = ReportAsync(outcome.Job.EntityId, outcome.Succeeded ? ReceiptPrintStatus.Printed : ReceiptPrintStatus.Failed);
    }

    private async Task ReportAsync(int paymentId, ReceiptPrintStatus status)
    {
        try
        {
            var result = await _billing.RecordReceiptPrintAsync(paymentId, status);
            if (!result.Success)
            {
                _logger.LogWarning("Receipt print status of payment {Id} was not stored: {Message}", paymentId, result.Message);
                return;
            }

            _ui.Post(() => Reported?.Invoke(paymentId, status));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Receipt print status of payment {Id} was not stored", paymentId);
        }
    }
}
