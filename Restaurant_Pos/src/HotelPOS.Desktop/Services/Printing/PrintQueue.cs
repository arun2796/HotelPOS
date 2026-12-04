using System.Collections.Concurrent;
using System.Threading.Channels;
using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Services.Ui;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Desktop.Services.Printing;

public interface IPrintService
{
    Task PrintAsync(PrintJob job, CancellationToken cancellationToken = default);
}

// PRN-006: a job that only pulses the cash drawer (manual "No sale" / test). Pin 0 = connector 1, 1 = connector 2.
public sealed record DrawerKickDocument(int Pin);

public sealed class PrintService : IPrintService
{
    private readonly EscPosRenderer _escPos;
    private readonly RawPrinterChannel _raw;
    private readonly NetworkPrinterChannel _network;
    private readonly IWindowsPrinterChannel _windows;

    public PrintService(EscPosRenderer escPos, RawPrinterChannel raw, NetworkPrinterChannel network, IWindowsPrinterChannel windows)
    {
        _escPos = escPos;
        _raw = raw;
        _network = network;
        _windows = windows;
    }

    public async Task PrintAsync(PrintJob job, CancellationToken cancellationToken = default)
    {
        var profile = job.Profile;
        var copies = Math.Clamp(job.Copies, 1, PrintLimits.MaxCopies);
        if (job.Document is DrawerKickDocument kick)
        {
            if (profile.Kind == PrinterKind.Windows)
            {
                throw new PrintException("The cash drawer opens through a thermal printer (raw or network), not through a Windows driver printer.");
            }

            var pulse = new byte[] { 0x1B, (byte)'@' }.Concat(EscPosRenderer.DrawerKick(kick.Pin)).ToArray();
            await (profile.Kind == PrinterKind.Network ? (IEscPosChannel)_network : _raw).SendAsync(pulse, profile, cancellationToken);
            return;
        }

        if (profile.Kind == PrinterKind.Windows)
        {
            await _windows.PrintAsync(job.Document, profile, copies, cancellationToken);
            return;
        }

        var bytes = _escPos.Render(job.Document, profile);
        IEscPosChannel channel = profile.Kind == PrinterKind.Network ? _network : _raw;
        for (var copy = 0; copy < copies; copy++)
        {
            await channel.SendAsync(bytes, profile, cancellationToken);
        }
    }
}

// Uncertain: the printer got some bytes before the connection broke, so the paper may already be (partly) out (PRN-004). Retry is the
// user's decision, never the queue's.
public sealed record FailedPrintJob(PrintJob Job, string Error, DateTime FailedAtUtc)
{
    public bool Uncertain { get; init; }
}

// How a queued job ended, after its retries: the print log screen shows it inline.
public sealed class PrintOutcome : EventArgs
{
    public PrintOutcome(PrintJob job, bool succeeded, string? error)
    {
        Job = job;
        Succeeded = succeeded;
        Error = error;
    }

    public PrintJob Job { get; }

    public bool Succeeded { get; }

    public string? Error { get; }
}

public sealed class PrintQueueOptions
{
    public IReadOnlyList<TimeSpan> RetryDelays { get; init; } = new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5) };

    public TimeSpan KeepFailedFor { get; init; } = TimeSpan.FromHours(8);

    // PRN-003: after this many failed jobs in a row a printer is marked Offline and its next jobs fail at once for BreakerOpenFor,
    // so a dead kitchen printer costs no retry time. After that one job is let through as a trial: success closes the breaker.
    public int BreakerThreshold { get; init; } = 3;

    public TimeSpan BreakerOpenFor { get; init; } = TimeSpan.FromSeconds(30);

    // PRN-004: a printer's reported state is trusted for this long before the next job asks again.
    public TimeSpan StatusMaxAge { get; init; } = TimeSpan.FromSeconds(10);
}

// What the queue knows about one printer (a lane): shown on the Printers screen and as a badge in the status bar.
public sealed record PrinterHealth(string Target, PrinterState State, int ConsecutiveFailures, DateTime? OfflineUntilUtc, string? LastError, int Queued)
{
    public bool IsOffline => State == PrinterState.Offline;
}

public interface IPrintQueue
{
    event EventHandler? Changed;

    event EventHandler<PrintOutcome>? Completed;

    int FailedCount { get; }

    IReadOnlyList<FailedPrintJob> Failed { get; }

    // PRN-003: one entry per printer that has had a job this session.
    IReadOnlyList<PrinterHealth> Printers { get; }

    void Enqueue(PrintJob job);

    void Retry(FailedPrintJob failed);

    void RetryAll();

    void Discard(FailedPrintJob failed);

    void DiscardAll();
}

// PRN-003: one lane (a channel and a worker) per printer target, so a jammed or dead kitchen printer never delays a receipt on
// another printer. Jobs of the same printer stay in order. Each lane has a circuit breaker and, when a status probe is supplied, asks the
// printer how it is before and after a job (PRN-004).
public sealed class PrintQueue : IPrintQueue, IDisposable
{
    private readonly IPrintService _printer;
    private readonly INotificationService _notifications;
    private readonly ILogger<PrintQueue> _logger;
    private readonly PrintQueueOptions _options;
    private readonly ConcurrentDictionary<string, Lane> _lanes = new();
    private readonly List<FailedPrintJob> _failed = new();
    private readonly CancellationTokenSource _stopping = new();

    private readonly IPrintCopyReporter? _copies;
    private readonly IPrinterStatusProbe? _probe;

    public PrintQueue(
        IPrintService printer,
        INotificationService notifications,
        ILogger<PrintQueue> logger,
        PrintQueueOptions? options = null,
        IPrintCopyReporter? copies = null,
        IPrinterStatusProbe? probe = null)
    {
        _printer = printer;
        _notifications = notifications;
        _logger = logger;
        _options = options ?? new PrintQueueOptions();
        _copies = copies;
        _probe = probe;
    }

    public event EventHandler? Changed;

    public event EventHandler<PrintOutcome>? Completed;

    public int FailedCount
    {
        get
        {
            lock (_failed)
            {
                return _failed.Count;
            }
        }
    }

    public IReadOnlyList<FailedPrintJob> Failed
    {
        get
        {
            lock (_failed)
            {
                return _failed.ToList();
            }
        }
    }

    public IReadOnlyList<PrinterHealth> Printers => _lanes.Values
        .Select(l => l.Snapshot())
        .OrderBy(p => p.Target, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public void Enqueue(PrintJob job)
    {
        Prune();
        var lane = _lanes.GetOrAdd(KeyOf(job.Profile), _ => StartLane(job.Profile));
        lane.Enqueued();
        lane.Jobs.Writer.TryWrite(job);
    }

    public void Retry(FailedPrintJob failed)
    {
        Remove(failed);
        if (failed.Job.Renew is { } renew)
        {
            // A logged copy that failed keeps its number; the retry prints the next copy (DUPLICATE).
            _ = RenewAsync(renew);
            return;
        }

        Enqueue(failed.Job with { NotifyOnSuccess = true });
    }

    private async Task RenewAsync(Func<Task<PrintJob?>> renew)
    {
        try
        {
            if (await renew() is { } job)
            {
                Enqueue(job with { NotifyOnSuccess = true });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reserve a new copy for the retry");
        }
    }

    public void RetryAll()
    {
        foreach (var failed in Failed)
        {
            Retry(failed);
        }
    }

    public void Discard(FailedPrintJob failed) => Remove(failed);

    public void DiscardAll()
    {
        lock (_failed)
        {
            _failed.Clear();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _stopping.Cancel();
        foreach (var lane in _lanes.Values)
        {
            lane.Jobs.Writer.TryComplete();
        }

        _stopping.Dispose();
    }

    // Completes when every lane has drained (the lanes run until Dispose, so this is for tests that dispose first).
    internal Task Idle => Task.WhenAll(_lanes.Values.Select(l => l.Worker));

    private static string KeyOf(PrinterProfile profile) => $"{(int)profile.Kind}|{profile.Target}";

    private Lane StartLane(PrinterProfile profile)
    {
        var lane = new Lane(profile.Target);
        lane.Worker = Task.Run(() => RunAsync(lane, profile, _stopping.Token));
        return lane;
    }

    private async Task RunAsync(Lane lane, PrinterProfile profile, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var job in lane.Jobs.Reader.ReadAllAsync(cancellationToken))
            {
                try
                {
                    await ProcessAsync(lane, profile, job, cancellationToken);
                }
                finally
                {
                    lane.Finished();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ProcessAsync(Lane lane, PrinterProfile profile, PrintJob job, CancellationToken cancellationToken)
    {
        // The breaker is open: this printer failed several jobs in a row a moment ago. Fail at once instead of spending the retry delays.
        if (lane.IsOpen(DateTime.UtcNow))
        {
            Fail(job, $"Printer {job.Profile.Target} is offline. It will be tried again in a moment; use Retry once it is back.", uncertain: false);
            return;
        }

        // PRN-004: ask the printer first (cached for StatusMaxAge) so paper-out and an open cover are named instead of silently "printed".
        if (_probe is not null && lane.StatusIsStale(_options.StatusMaxAge))
        {
            var status = await SafeProbeAsync(profile, cancellationToken);
            lane.SetState(status.State);
            if (status.State is PrinterState.PaperOut or PrinterState.CoverOpen)
            {
                lane.RecordFailure(_options, status.Message);
                Fail(job, $"Printer {job.Profile.Target}: {status.Message.ToLowerInvariant()}. Fix it, then Retry.", uncertain: false);
                return;
            }
        }

        string? lastError = null;
        var uncertain = false;
        for (var attempt = 0; attempt <= _options.RetryDelays.Count; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(_options.RetryDelays[attempt - 1], cancellationToken);
            }

            try
            {
                await _printer.PrintAsync(job, cancellationToken);
                _logger.LogInformation("Printed {Title} on {Printer} (attempt {Attempt})", job.Title, job.Profile.Target, attempt + 1);

                // After the job: a printer that now reports paper out or an open cover may not have printed it.
                if (_probe is not null && await SafeProbeAsync(profile, cancellationToken) is { State: PrinterState.PaperOut or PrinterState.CoverOpen } after)
                {
                    lane.SetState(after.State);
                    lane.RecordFailure(_options, after.Message);
                    Fail(job, $"Printer {job.Profile.Target} reports \"{after.Message.ToLowerInvariant()}\" after the job, so it may not have printed. Check it, then Retry.", uncertain: true);
                    return;
                }

                lane.RecordSuccess();
                if (job.NotifyOnSuccess)
                {
                    _notifications.Success($"{job.Title} printed.");
                }

                Report(job, true, null);
                Completed?.Invoke(this, new PrintOutcome(job, true, null));
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (PrintUncertainException ex)
            {
                // Bytes already reached the printer: do not resend by ourselves (PRN-004), the user decides.
                lastError = ex.Message;
                uncertain = true;
                _logger.LogWarning(ex, "Print of {Title} on {Printer} broke after data was sent", job.Title, job.Profile.Target);
                break;
            }
            catch (Exception ex)
            {
                lastError = ex is PrintException ? ex.Message : $"Printing failed: {ex.Message}";
                _logger.LogWarning(ex, "Print attempt {Attempt} of {Title} on {Printer} failed", attempt + 1, job.Title, job.Profile.Target);
            }
        }

        lane.RecordFailure(_options, lastError);
        Fail(job, lastError ?? "Printing failed.", uncertain);
    }

    private async Task<PrinterStatus> SafeProbeAsync(PrinterProfile profile, CancellationToken cancellationToken)
    {
        try
        {
            return await _probe!.ProbeAsync(profile, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Status probe of {Printer} failed", profile.Target);
            return PrinterStatus.Of(PrinterState.Unknown);
        }
    }

    private void Fail(PrintJob job, string error, bool uncertain)
    {
        var failed = new FailedPrintJob(job, error, DateTime.UtcNow) { Uncertain = uncertain };
        lock (_failed)
        {
            _failed.Add(failed);
        }

        _logger.LogError("{Title} could not be printed on {Printer}: {Error}", job.Title, job.Profile.Target, failed.Error);
        Report(job, false, failed.Error);
        _notifications.Error(uncertain ? $"{job.Title} may have printed only in part. {failed.Error}" : $"{job.Title} was not printed. {failed.Error}", "Retry", () => Retry(failed));
        Changed?.Invoke(this, EventArgs.Empty);
        Completed?.Invoke(this, new PrintOutcome(job, false, failed.Error));
    }

    // The server's print log learns whether the copy came out; the report never holds up the next job.
    private void Report(PrintJob job, bool succeeded, string? error)
    {
        if (_copies is not null && job.PrintLogId is { } logId)
        {
            _ = _copies.ReportAsync(logId, succeeded, error);
        }
    }

    private void Remove(FailedPrintJob failed)
    {
        bool removed;
        lock (_failed)
        {
            removed = _failed.Remove(failed);
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Prune()
    {
        var cutoff = DateTime.UtcNow - _options.KeepFailedFor;
        int removed;
        lock (_failed)
        {
            removed = _failed.RemoveAll(f => f.FailedAtUtc < cutoff);
        }

        if (removed > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // One printer: its job channel, worker and breaker state. Counters are touched by the worker and read by the UI, so they lock.
    private sealed class Lane
    {
        private readonly object _gate = new();
        private readonly string _target;
        private int _failures;
        private int _queued;
        private DateTime? _openUntil;
        private string? _lastError;
        private PrinterState _state = PrinterState.Unknown;
        private DateTime _stateAt = DateTime.MinValue;

        public Lane(string target)
        {
            _target = target;
        }

        public Channel<PrintJob> Jobs { get; } = Channel.CreateUnbounded<PrintJob>();

        public Task Worker { get; set; } = Task.CompletedTask;

        public void Enqueued()
        {
            lock (_gate)
            {
                _queued++;
            }
        }

        public void Finished()
        {
            lock (_gate)
            {
                _queued = Math.Max(0, _queued - 1);
            }
        }

        public bool IsOpen(DateTime nowUtc)
        {
            lock (_gate)
            {
                return _openUntil is { } until && until > nowUtc;
            }
        }

        public bool StatusIsStale(TimeSpan maxAge)
        {
            lock (_gate)
            {
                return DateTime.UtcNow - _stateAt > maxAge;
            }
        }

        public void SetState(PrinterState state)
        {
            lock (_gate)
            {
                _state = state;
                _stateAt = DateTime.UtcNow;
            }
        }

        public void RecordSuccess()
        {
            lock (_gate)
            {
                _failures = 0;
                _openUntil = null;
                _lastError = null;
                _state = _state == PrinterState.Unknown ? PrinterState.Unknown : PrinterState.Online;
            }
        }

        public void RecordFailure(PrintQueueOptions options, string? error)
        {
            lock (_gate)
            {
                _failures++;
                _lastError = error;
                if (_failures >= options.BreakerThreshold)
                {
                    // Also the re-open after a failed trial job: _failures stays at or above the threshold until a success.
                    _openUntil = DateTime.UtcNow + options.BreakerOpenFor;
                    _state = PrinterState.Offline;
                }
            }
        }

        public PrinterHealth Snapshot()
        {
            lock (_gate)
            {
                return new PrinterHealth(_target, _state, _failures, _openUntil is { } until && until > DateTime.UtcNow ? until : null, _lastError, _queued);
            }
        }
    }
}
