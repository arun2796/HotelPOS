using HotelPOS.Api.Common;
using HotelPOS.Application.Features.Print.Commands;
using HotelPOS.Application.Features.Print.Queries;
using HotelPOS.Contracts.Common;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HotelPOS.Api.Controllers;

[Route("api/print")]
[Authorize]
public sealed class PrintController : ApiControllerBase
{
    private const string Managers = Roles.Admin + "," + Roles.Manager;
    private const string KotReaders = Managers + "," + Roles.Kitchen + "," + Roles.Waiter;
    private const string InvoiceReaders = Managers + "," + Roles.Cashier + "," + Roles.Waiter;
    private const string Desk = Managers + "," + Roles.Cashier;

    [HttpGet("kot/{ticketId:int}")]
    [Authorize(Roles = KotReaders)]
    [ProducesResponseType<ApiResponse<KitchenTicketDocument>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Kot(int ticketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetKitchenTicketDocumentQuery(ticketId), cancellationToken));

    [HttpGet("invoice/{billId:int}")]
    [Authorize(Roles = InvoiceReaders)]
    [ProducesResponseType<ApiResponse<InvoiceDocument>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Invoice(int billId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetInvoiceDocumentQuery(billId), cancellationToken));

    [HttpGet("receipt/{paymentId:int}")]
    [Authorize(Roles = Desk)]
    [ProducesResponseType<ApiResponse<ReceiptDocument>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Receipt(int paymentId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetReceiptDocumentQuery(paymentId), cancellationToken));

    // Phase 18 (PRN-006): audit of a manual cash drawer opening; the terminal pulses the drawer only after this succeeds.
    [HttpPost("drawer")]
    [Authorize(Roles = Desk)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Drawer(DrawerOpenRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new RecordDrawerOpenedCommand(request), cancellationToken), "Drawer opening recorded.");

    [HttpPost("reprints")]
    [Authorize(Roles = Desk)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reprint(ReprintRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new RecordReprintCommand(request), cancellationToken), "Reprint recorded.");

    // Phase 14 print log: reserve the next copy before printing (the GET reads above stay as the preview, no copy).
    [HttpPost("kot/{ticketId:int}/copies")]
    [Authorize(Roles = KotReaders)]
    [Idempotent]
    [ProducesResponseType<ApiResponse<KitchenTicketDocument>>(StatusCodes.Status200OK)]
    public Task<IActionResult> KotCopy(int ticketId, ReserveCopyRequest request, CancellationToken cancellationToken) =>
        ReserveAsync(PrintDocumentType.Kot, ticketId, request, cancellationToken);

    // Phase 8 (PRN-001): open tickets and CANCEL / AMEND slips of the station that have no printed copy yet.
    [HttpGet("kot/pending")]
    [Authorize(Policy = Permissions.KitchenView)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<PendingKotDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PendingKots([FromQuery] int? stationId, [FromQuery] DateTime? since, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetPendingKotsQuery(stationId, since), cancellationToken));

    // Phase 8 (PRN-005): the CANCEL / AMEND slip of a void ticket: preview, printed copy and PDF.
    [HttpGet("kot-amendment/{voidTicketId:int}")]
    [Authorize(Roles = KotReaders)]
    [ProducesResponseType<ApiResponse<KitchenTicketDocument>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> KotAmendment(int voidTicketId, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetKotAmendmentDocumentQuery(voidTicketId), cancellationToken));

    [HttpPost("kot-amendment/{voidTicketId:int}/copies")]
    [Authorize(Roles = KotReaders)]
    [Idempotent]
    [ProducesResponseType<ApiResponse<KitchenTicketDocument>>(StatusCodes.Status200OK)]
    public Task<IActionResult> KotAmendmentCopy(int voidTicketId, ReserveCopyRequest request, CancellationToken cancellationToken) =>
        ReserveAsync(PrintDocumentType.KotAmendment, voidTicketId, request, cancellationToken);

    [HttpGet("kot-amendment/{voidTicketId:int}.pdf")]
    [Authorize(Roles = KotReaders)]
    [Produces("application/pdf", "application/json")]
    public Task<IActionResult> KotAmendmentPdf(int voidTicketId, [FromQuery] string? paper, [FromQuery] long? logId, CancellationToken cancellationToken) =>
        PdfAsync(PrintDocumentType.KotAmendment, voidTicketId, paper, cancellationToken, logId);

    [HttpPost("invoice/{billId:int}/copies")]
    [Authorize(Roles = InvoiceReaders)]
    [Idempotent]
    [ProducesResponseType<ApiResponse<InvoiceDocument>>(StatusCodes.Status200OK)]
    public Task<IActionResult> InvoiceCopy(int billId, ReserveCopyRequest request, CancellationToken cancellationToken) =>
        ReserveAsync(PrintDocumentType.Invoice, billId, request, cancellationToken);

    [HttpPost("receipt/{paymentId:int}/copies")]
    [Authorize(Roles = Desk)]
    [Idempotent]
    [ProducesResponseType<ApiResponse<ReceiptDocument>>(StatusCodes.Status200OK)]
    public Task<IActionResult> ReceiptCopy(int paymentId, ReserveCopyRequest request, CancellationToken cancellationToken) =>
        ReserveAsync(PrintDocumentType.Receipt, paymentId, request, cancellationToken);

    // Every role prints something (KOT, invoice or receipt); the command lets only the reserving user, terminal or a
    // manager report the result.
    [HttpPut("copies/{logId:long}")]
    [ProducesResponseType<ApiResponse<PrintLogDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> CompleteCopy(long logId, CompletePrintRequest request, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new CompletePrintCommand(logId, request), cancellationToken));

    [HttpGet("invoice/{billId:int}.pdf")]
    [Authorize(Roles = InvoiceReaders)]
    [Produces("application/pdf", "application/json")]
    public Task<IActionResult> InvoicePdf(int billId, [FromQuery] string? paper, CancellationToken cancellationToken) =>
        PdfAsync(PrintDocumentType.Invoice, billId, paper, cancellationToken);

    // Phase 22 P6: the kitchen ticket as a PDF for browsers (80 mm roll unless ?paper= says otherwise). With ?logId= it
    // renders the copy that POST kot/{id}/copies reserved; without, it logs its own PDF copy like the receipt PDF.
    [HttpGet("kot/{ticketId:int}.pdf")]
    [Authorize(Roles = KotReaders)]
    [Produces("application/pdf", "application/json")]
    public Task<IActionResult> KotPdf(int ticketId, [FromQuery] string? paper, [FromQuery] long? logId, CancellationToken cancellationToken) =>
        PdfAsync(PrintDocumentType.Kot, ticketId, paper, cancellationToken, logId);

    [HttpGet("receipt/{paymentId:int}.pdf")]
    [Authorize(Roles = Desk)]
    [Produces("application/pdf", "application/json")]
    public Task<IActionResult> ReceiptPdf(int paymentId, [FromQuery] string? paper, CancellationToken cancellationToken) =>
        PdfAsync(PrintDocumentType.Receipt, paymentId, paper, cancellationToken);

    // Phase 18 (PRN-007): copies this terminal printed that are failed or unconfirmed, from the server log (survives a restart).
    // Managers may pass deviceId or allDevices. No role gate: every role prints something and the handler scopes the answer.
    [HttpGet("failures")]
    [ProducesResponseType<ApiResponse<IReadOnlyList<PrintFailureDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Failures([FromQuery] Guid? deviceId, [FromQuery] bool allDevices, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetPrintFailuresQuery(deviceId, allDevices), cancellationToken));

    [HttpGet("{type}/{id:int}/history")]
    [Authorize(Policy = Permissions.BillingOperate)]
    [ProducesResponseType<ApiResponse<IReadOnlyList<PrintLogDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> History(PrintDocumentType type, int id, CancellationToken cancellationToken) =>
        FromResult(await Sender.Send(new GetPrintHistoryQuery(type, id), cancellationToken));

    private async Task<IActionResult> ReserveAsync(PrintDocumentType type, int id, ReserveCopyRequest request, CancellationToken cancellationToken)
    {
        Guid? key = Guid.TryParse(Request.Headers[PosHeaders.IdempotencyKey], out var parsed) ? parsed : null;
        return FromResult(await Sender.Send(new ReserveCopyCommand(type, id, request, key), cancellationToken));
    }

    private async Task<IActionResult> PdfAsync(PrintDocumentType type, int id, string? paper, CancellationToken cancellationToken, long? logId = null)
    {
        var result = await Sender.Send(new GetDocumentPdfCommand(type, id, paper, logId), cancellationToken);
        return result.IsSuccess ? File(result.Value.Content, result.Value.ContentType, result.Value.FileName) : Failure(result.Error!);
    }
}
