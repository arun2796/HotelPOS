using HotelPOS.Contracts.Enums;
using HotelPOS.Contracts.Print;
using HotelPOS.Contracts.Realtime;
using HotelPOS.Desktop.Modules.Common;
using HotelPOS.Desktop.Modules.Printing;
using HotelPOS.Desktop.Services.Api;
using HotelPOS.Desktop.Services.Auth;
using HotelPOS.Desktop.Services.Configuration;
using HotelPOS.Desktop.Services.Navigation;
using HotelPOS.Desktop.Services.Realtime;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Desktop.Services.Printing;

public interface IDocumentPrinter
{
    bool CanPrint(PrintDocumentType type);

    // Fetches the document from the server and queues it; false when this terminal has no printer for it.
    // autoPrint: the terminal's automatic KOT printing claims the document on the server (PRN-001); a 409 means another terminal has it.
    Task<bool> PrintAsync(PrintDocumentType type, int entityId, bool quietWhenUnconfigured = false, bool autoPrint = false);

    Task AutoPrintAsync(PrintDocumentType type, int entityId);

    Task<bool> ReprintAsync(PrintDocumentType type, int entityId, string reason);

    Task PreviewAsync(PrintDocumentType type, int entityId, string returnModule);

    void Print(PrintJob job);

    Task TestPrintAsync(PrintDocumentType type, PrinterProfile profile);

    // PRN-008: prints a kitchen ticket or slip on the printer set for its station (Settings.KotPrinters), else the terminal's Kot printer.
    Task<bool> PrintForStationAsync(PrintDocumentType type, int entityId, int stationId, bool autoPrint);

    // PRN-006: this terminal has a receipt printer wired to a cash drawer.
    bool CanOpenDrawer { get; }

    // PRN-006: "No sale": audited with the reason, then the drawer is pulsed through the receipt printer set to open it.
    Task<bool> OpenDrawerAsync(string reason);
}

public sealed class DocumentPrinter : IDocumentPrinter
{
    private readonly IPrintApi _api;
    private readonly IPrinterProfiles _profiles;
    private readonly IPrintQueue _queue;
    private readonly IPrintService _printer;
    private readonly INavigationService _navigation;
    private readonly INotificationService _notifications;
    private readonly IClientSettingsService _settings;
    private readonly IAuthSession _session;

    // PAY-004: held only so the container creates the reporter with the printer; it listens to the queue by itself.
    private readonly ReceiptPrintReporter? _receiptReporter;

    public DocumentPrinter(
        IPrintApi api,
        IPrinterProfiles profiles,
        IPrintQueue queue,
        IPrintService printer,
        INavigationService navigation,
        INotificationService notifications,
        IClientSettingsService settings,
        IAuthSession session,
        ReceiptPrintReporter? receiptReporter = null)
    {
        _receiptReporter = receiptReporter;
        _api = api;
        _profiles = profiles;
        _queue = queue;
        _printer = printer;
        _navigation = navigation;
        _notifications = notifications;
        _settings = settings;
        _session = session;
    }

        // A CANCEL / AMEND slip goes to the kitchen printer of the terminal, like the ticket it changes.
    private static PrintDocumentType ProfileType(PrintDocumentType type) => type == PrintDocumentType.KotAmendment ? PrintDocumentType.Kot : type;

    public bool CanPrint(PrintDocumentType type) => _profiles.For(ProfileType(type)) is not null;


    public Task<bool> PrintAsync(PrintDocumentType type, int entityId, bool quietWhenUnconfigured = false, bool autoPrint = false) =>
        PrintCoreAsync(type, entityId, _profiles.For(ProfileType(type)), quietWhenUnconfigured, autoPrint, reprintReason: null);

    public Task<bool> PrintForStationAsync(PrintDocumentType type, int entityId, int stationId, bool autoPrint) =>
        PrintCoreAsync(type, entityId, _profiles.ForKotStation(stationId) ?? _profiles.For(ProfileType(type)), quietWhenUnconfigured: true, autoPrint, reprintReason: null);

    private async Task<bool> PrintCoreAsync(PrintDocumentType type, int entityId, PrinterProfile? profile, bool quietWhenUnconfigured, bool autoPrint, string? reprintReason)
    {
        if (profile is null)
        {
            if (!quietWhenUnconfigured)
            {
                // Only Admin and Manager have the Printers screen; a cashier has to ask.
                var hint = _session.HasAnyRole(ModuleRegistry.Find(ModuleRegistry.Printers)!.Roles)
                    ? "Set one up under Printers in the menu."
                    : "Ask a manager to set one up under Printers.";
                _notifications.Warning($"No {Label(type).ToLowerInvariant()} printer is set up on this terminal. {hint}");
            }

            return false;
        }

        // PRN-008: two quick clicks on Print are one request (a manual print only; automatic prints are claimed on the server).
        if (!autoPrint && IsDoubleClick(type, entityId))
        {
            _notifications.Info("That was just sent to the printer.");
            return true;
        }

        // Every physical copy is a logged copy with its own number (Phase 14): the first one ever printed is the
        // original, every later one says DUPLICATE.
        var job = await ReserveAsync(type, entityId, profile, autoPrint, reprintReason);
        if (job is null)
        {
            return false;
        }

        _queue.Enqueue(job);
        var copies = Math.Clamp(Math.Max(profile.Copies, job.Document is InvoiceDocument invoice ? invoice.Copies : 1), 1, PrintLimits.MaxCopies);
        for (var copy = 1; copy < copies; copy++)
        {
            if (await ReserveAsync(type, entityId, profile, autoPrint, reprintReason) is { } next)
            {
                _queue.Enqueue(next);
            }
        }

        return true;
    }

    public Task AutoPrintAsync(PrintDocumentType type, int entityId) =>
        _profiles.AutoPrint(ProfileType(type)) ? PrintAsync(type, entityId, quietWhenUnconfigured: true, autoPrint: true) : Task.CompletedTask;

    public async Task<bool> ReprintAsync(PrintDocumentType type, int entityId, string reason)
    {
        if (!CanPrint(type))
        {
            return await PrintAsync(type, entityId);
        }

        // Kitchen tickets and slips carry the reason on the reserved copy itself (the server requires it and prints it on the paper);
        // invoices and receipts keep the separate audit entry.
        if (type is PrintDocumentType.Kot or PrintDocumentType.KotAmendment)
        {
            return await PrintCoreAsync(type, entityId, _profiles.For(ProfileType(type)), quietWhenUnconfigured: false, autoPrint: false, reprintReason: reason);
        }

        var recorded = await _api.RecordReprintAsync(new ReprintRequest { DocumentType = type, EntityId = entityId, Reason = reason });
        if (!recorded.Success)
        {
            _notifications.Error(ApiFailures.Describe(recorded), recorded.CorrelationId);
            return false;
        }

        return await PrintAsync(type, entityId);
    }

    public async Task PreviewAsync(PrintDocumentType type, int entityId, string returnModule)
    {
        var profile = _profiles.For(ProfileType(type)) ?? new PrinterProfile { Kind = PrinterKind.Windows };
        var job = await FetchAsync(type, entityId, profile);
        if (job is not null)
        {
            await _navigation.NavigateToPageAsync<PrintPreviewViewModel>(new PrintPreviewContext(job, returnModule, CanPrint(type)));
        }
    }

    // A previewed document carries no copy number; printing it reserves the next copy first (Phase 14), so the paper
    // says DUPLICATE when it is not the first copy.
    public void Print(PrintJob job)
    {
        if (job.PrintLogId is null && job.EntityId > 0 && job.Document is KitchenTicketDocument or InvoiceDocument or ReceiptDocument)
        {
            _ = PrintReservedAsync(job);
            return;
        }

        _queue.Enqueue(job);
    }

    private async Task PrintReservedAsync(PrintJob preview)
    {
        if (await ReserveAsync(preview.Type, preview.EntityId, preview.Profile, autoPrint: false) is { } job)
        {
            _queue.Enqueue(job with { NotifyOnSuccess = preview.NotifyOnSuccess });
        }
    }

    public Task TestPrintAsync(PrintDocumentType type, PrinterProfile profile) =>
        _printer.PrintAsync(new PrintJob(type, 0, "Test page", new TestPrintDocument
        {
            DeviceName = _settings.Current.DeviceName,
            ProfileName = Label(type),
            Target = profile.Target,
            PrintedAtUtc = DateTime.UtcNow,
        }, profile, 1));

    public static string Label(PrintDocumentType type) => type switch
    {
        PrintDocumentType.Kot => "Kitchen ticket",
        PrintDocumentType.KotAmendment => "Kitchen CANCEL / AMEND slip",
        PrintDocumentType.Invoice => "Invoice",
        _ => "Receipt",
    };

    private async Task<PrintJob?> FetchAsync(PrintDocumentType type, int entityId, PrinterProfile profile)
    {
        switch (type)
        {
            case PrintDocumentType.Kot:
                var kot = await _api.GetKotAsync(entityId);
                return kot.Data is { } ticket
                    ? new PrintJob(type, entityId, $"KOT {ticket.TicketNumber}", ticket, profile, profile.Copies)
                    : Fail(kot);
            case PrintDocumentType.KotAmendment:
                var slip = await _api.GetKotAmendmentAsync(entityId);
                return slip.Data is { } amend
                    ? new PrintJob(type, entityId, $"{amend.SlipKind} {amend.SlipNumber}", amend, profile, profile.Copies)
                    : Fail(slip);
            case PrintDocumentType.Invoice:
                var invoice = await _api.GetInvoiceAsync(entityId);
                // The server's copy count (PrintInvoiceCopies) wins unless the terminal asks for more.
                return invoice.Data is { } bill
                    ? new PrintJob(type, entityId, $"Invoice {bill.InvoiceNumber ?? "#" + bill.BillNumber}", bill, profile, Math.Max(profile.Copies, bill.Copies))
                    : Fail(invoice);
            default:
                var receipt = await _api.GetReceiptAsync(entityId);
                return receipt.Data is { } payment
                    ? new PrintJob(type, entityId, $"Receipt {payment.InvoiceNumber ?? "#" + payment.BillId}", payment, profile, profile.Copies)
                    : Fail(receipt);
        }
    }

    // Reserves the next copy on the server and makes it a one-copy job that reports its result to the print log.
    private async Task<PrintJob?> ReserveAsync(PrintDocumentType type, int entityId, PrinterProfile profile, bool autoPrint = false, string? reprintReason = null)
    {
        var request = new ReserveCopyRequest
        {
            PrinterName = profile.Target,
            AutoPrint = autoPrint,
            IsReprint = !string.IsNullOrWhiteSpace(reprintReason),
            Reason = string.IsNullOrWhiteSpace(reprintReason) ? null : reprintReason.Trim(),
        };
        var key = Guid.NewGuid();
        PrintJob? job;
        switch (type)
        {
            case PrintDocumentType.KotAmendment:
                var slip = await _api.ReserveCopyAsync<KitchenTicketDocument>(type, entityId, request, key);
                job = slip.Data is { } amend
                    ? new PrintJob(type, entityId, Titled($"{amend.SlipKind} {amend.SlipNumber}", amend.CopyNumber), amend, profile, 1) { PrintLogId = amend.PrintLogId, DocumentNumber = amend.SlipNumber }
                    : FailQuietly(slip, autoPrint);
                break;
            case PrintDocumentType.Kot:
                var kot = await _api.ReserveCopyAsync<KitchenTicketDocument>(type, entityId, request, key);
                job = kot.Data is { } ticket
                    ? new PrintJob(type, entityId, Titled($"KOT {ticket.TicketNumber}", ticket.CopyNumber), ticket, profile, 1) { PrintLogId = ticket.PrintLogId, DocumentNumber = ticket.TicketNumber }
                    : FailQuietly(kot, autoPrint);
                break;
            case PrintDocumentType.Invoice:
                var invoice = await _api.ReserveCopyAsync<InvoiceDocument>(type, entityId, request, key);
                job = invoice.Data is { } bill
                    ? new PrintJob(type, entityId, Titled($"Invoice {bill.InvoiceNumber ?? "#" + bill.BillNumber}", bill.CopyNumber), bill, profile, 1) { PrintLogId = bill.PrintLogId, DocumentNumber = bill.InvoiceNumber }
                    : Fail(invoice);
                break;
            default:
                var receipt = await _api.ReserveCopyAsync<ReceiptDocument>(type, entityId, request, key);
                job = receipt.Data is { } payment
                    ? new PrintJob(type, entityId, Titled($"Receipt {payment.InvoiceNumber ?? "#" + payment.BillId}", payment.CopyNumber), payment, profile, 1) { PrintLogId = payment.PrintLogId, DocumentNumber = payment.InvoiceNumber }
                    : Fail(receipt);
                break;
        }

        return job is null ? null : job with { Renew = () => ReserveAsync(type, entityId, profile, autoPrint, reprintReason) };
    }

    // PRN-008: the same document asked for twice within a few seconds is a double click, not two copies. A retry of a failed copy and a
    // reprint minutes later are separate requests and pass.
    private static readonly TimeSpan DoubleClickWindow = TimeSpan.FromSeconds(5);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _recent = new();

    private bool IsDoubleClick(PrintDocumentType type, int entityId)
    {
        var now = DateTime.UtcNow;
        foreach (var stale in _recent.Where(r => now - r.Value > DoubleClickWindow).Select(r => r.Key).ToList())
        {
            _recent.TryRemove(stale, out _);
        }

        var key = $"{type}:{entityId}";
        if (_recent.TryGetValue(key, out var first) && now - first <= DoubleClickWindow)
        {
            return true;
        }

        _recent[key] = now;
        return false;
    }

    public bool CanOpenDrawer => _profiles.For(PrintDocumentType.Receipt) is { OpenDrawer: true } || _profiles.For(PrintDocumentType.Invoice) is { OpenDrawer: true };

    public async Task<bool> OpenDrawerAsync(string reason)
    {
        var profile = _profiles.For(PrintDocumentType.Receipt) is { OpenDrawer: true } receipt ? receipt
            : _profiles.For(PrintDocumentType.Invoice) is { OpenDrawer: true } invoice ? invoice
            : null;
        if (profile is null)
        {
            _notifications.Warning("No printer on this terminal opens the cash drawer. Turn on \"Open the cash drawer\" for the receipt printer under Printers.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            _notifications.Warning("Enter the reason for opening the cash drawer.");
            return false;
        }

        // The opening is audited first: a drawer that cannot be accounted for is not opened.
        var recorded = await _api.RecordDrawerOpenedAsync(new DrawerOpenRequest { Reason = reason.Trim() });
        if (!recorded.Success)
        {
            _notifications.Error(recorded.IsConnectionFailure ? "Connection unavailable: the drawer was not opened." : ApiFailures.Describe(recorded), recorded.CorrelationId);
            return false;
        }

        _queue.Enqueue(new PrintJob(PrintDocumentType.Receipt, 0, "Cash drawer", new DrawerKickDocument(profile.DrawerPin), profile, 1));
        return true;
    }

    private static string Titled(string title, int copyNumber) => copyNumber > 1 ? $"{title} (copy {copyNumber})" : title;

    // PRN-001: when another terminal already holds the automatic copy the server answers 409; that is not an error for this one.
    private PrintJob? FailQuietly<T>(ApiResult<T> result, bool autoPrint) =>
        autoPrint && result.StatusCode == System.Net.HttpStatusCode.Conflict ? null : Fail(result);

    private PrintJob? Fail<T>(ApiResult<T> result)
    {
        _notifications.Error(result.IsConnectionFailure ? "Connection unavailable: nothing was printed." : ApiFailures.Describe(result), result.CorrelationId);
        return null;
    }
}

public interface IKotAutoPrinter
{
    void Start();

    void Stop();
}

// Prints a kitchen ticket the moment it is created, on kitchen terminals that have a kitchen printer, and the CANCEL / AMEND slip
// of a line that changes after it was sent (PRN-005). PRN-001: tickets and slips missed while this terminal was offline,
// restarting or reconnecting are fetched from the server (GET api/print/kot/pending) on start, on every reconnect and every
// minute; each is claimed with AutoPrint=true so two kitchen PCs never both print the same one.
public sealed class KotAutoPrinter : IKotAutoPrinter
{
    private static readonly TimeSpan CatchUpEvery = TimeSpan.FromSeconds(60);

    private readonly IRealtimeClient _realtime;
    private readonly IClientSettingsService _settings;
    private readonly IDocumentPrinter _printer;
    private readonly ILogger<KotAutoPrinter> _logger;
    private readonly IPrintApi? _api;
    private readonly List<IDisposable> _subscriptions = new();
    private readonly SemaphoreSlim _catchUpLock = new(1, 1);
    private CancellationTokenSource? _loop;

    public KotAutoPrinter(IRealtimeClient realtime, IClientSettingsService settings, IDocumentPrinter printer, ILogger<KotAutoPrinter> logger, IPrintApi? api = null)
    {
        _realtime = realtime;
        _settings = settings;
        _printer = printer;
        _logger = logger;
        _api = api;
    }

    public void Start()
    {
        if (_subscriptions.Count > 0)
        {
            return;
        }

        _subscriptions.Add(_realtime.Subscribe<KitchenTicketCreatedEvent>(HubEvents.KitchenTicketCreated, OnTicketCreated));
        _subscriptions.Add(_realtime.Subscribe<KitchenTicketAmendedEvent>(HubEvents.KitchenTicketAmended, OnTicketAmended));
        if (_api is null)
        {
            return;
        }

        _realtime.Reconnected += OnReconnected;
        _loop = new CancellationTokenSource();
        _ = RunCatchUpLoopAsync(_loop.Token);
    }

    public void Stop()
    {
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
        _realtime.Reconnected -= OnReconnected;
        _loop?.Cancel();
        _loop = null;
    }

    public bool ShouldPrint(int stationId)
    {
        var settings = _settings.Current;
        return settings.DeviceType == DeviceType.Kitchen
            && settings.AutoPrintKot
            && (settings.StationId is null || settings.StationId == stationId)
            && (_printer.CanPrint(PrintDocumentType.Kot) || HasStationPrinter(stationId));
    }

    // PRN-008: a station with its own printer on this terminal (Settings.KotPrinters) prints on it; every other station keeps the plain path.
    private bool HasStationPrinter(int stationId) =>
        _settings.Current.KotPrinters.TryGetValue(stationId, out var profile) && PrinterProfiles.IsUsable(profile);

    private Task<bool> PrintTicketAsync(PrintDocumentType type, int documentId, int stationId) =>
        HasStationPrinter(stationId)
            ? _printer.PrintForStationAsync(type, documentId, stationId, autoPrint: true)
            : _printer.PrintAsync(type, documentId, quietWhenUnconfigured: true, autoPrint: true);

    private void OnTicketCreated(KitchenTicketCreatedEvent e)
    {
        if (!ShouldPrint(e.StationId))
        {
            return;
        }

        // The event only announces the ticket; the document itself always comes from the server.
        _ = PrintTicketAsync(PrintDocumentType.Kot, e.TicketId, e.StationId)
            .ContinueWith(t => _logger.LogError(t.Exception, "Auto-print of ticket {Ticket} failed", e.TicketNumber), TaskContinuationOptions.OnlyOnFaulted);
    }

    private void OnTicketAmended(KitchenTicketAmendedEvent e)
    {
        if (!ShouldPrint(e.StationId))
        {
            return;
        }

        _ = PrintTicketAsync(PrintDocumentType.KotAmendment, e.VoidTicketId, e.StationId)
            .ContinueWith(t => _logger.LogError(t.Exception, "Auto-print of slip {Slip} failed", e.SlipNumber), TaskContinuationOptions.OnlyOnFaulted);
    }

    private void OnReconnected(object? sender, EventArgs e) => _ = CatchUpAsync();

    private async Task RunCatchUpLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CatchUpAsync();
            using var timer = new PeriodicTimer(CatchUpEvery);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await CatchUpAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped (sign-out).
        }
    }

    // Prints what the server says has no printed copy yet. Safe to call at any time: the server's claim stops a second terminal,
    // and a ticket already printed by this terminal is no longer listed.
    public async Task CatchUpAsync()
    {
        var settings = _settings.Current;
        if (_api is null || settings.DeviceType != DeviceType.Kitchen || !settings.AutoPrintKot
            || !(_printer.CanPrint(PrintDocumentType.Kot) || settings.KotPrinters.Count > 0)
            || !await _catchUpLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            var pending = await _api.GetPendingKotsAsync(settings.StationId);
            if (!pending.Success || pending.Data is not { Count: > 0 } list)
            {
                return;
            }

            foreach (var item in list.OrderBy(p => p.CreatedAtUtc))
            {
                if (ShouldPrint(item.StationId))
                {
                    await PrintTicketAsync(item.DocumentType, item.DocumentId, item.StationId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Catching up missed kitchen tickets failed; will retry");
        }
        finally
        {
            _catchUpLock.Release();
        }
    }
}
