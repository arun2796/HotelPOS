using HotelPOS.Contracts.Print;
using HotelPOS.Desktop.Services.Api;
using Microsoft.Extensions.Logging;

namespace HotelPOS.Desktop.Services.Printing;

// PRN-007: the print queue's failed list lives in memory and is lost when the app restarts. The server's print log keeps every copy the
// terminal reported as failed (and every copy it never confirmed), so this reads it back: at sign-in, every two minutes and after a
// job finishes. The status bar badge and the Print log screen show it; Retry goes through the normal pipeline (next copy, DUPLICATE).
public interface IPrintFailureTracker
{
    event EventHandler? Changed;

    // Failed or unconfirmed copies of this terminal according to the server.
    IReadOnlyList<PrintFailureDto> Failures { get; }

    // The part of Failures the in-memory queue does not already show (so the badge does not count a job twice).
    int ServerOnlyCount { get; }

    void Start();

    void Stop();

    Task RefreshAsync();

    // Prints the next copy of every document in ServerOnly.
    Task RetryServerOnlyAsync();
}

public sealed class PrintFailureTracker : IPrintFailureTracker, IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan AfterJob = TimeSpan.FromSeconds(2);

    private readonly IPrintApi _api;
    private readonly IPrintQueue _queue;
    private readonly IDocumentPrinter _printer;
    private readonly ILogger<PrintFailureTracker> _logger;
    private IReadOnlyList<PrintFailureDto> _failures = Array.Empty<PrintFailureDto>();
    private CancellationTokenSource? _loop;

    public PrintFailureTracker(IPrintApi api, IPrintQueue queue, IDocumentPrinter printer, ILogger<PrintFailureTracker> logger)
    {
        _api = api;
        _queue = queue;
        _printer = printer;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<PrintFailureDto> Failures => _failures;

    public int ServerOnlyCount => ServerOnly().Count;

    public void Start()
    {
        if (_loop is not null)
        {
            return;
        }

        _loop = new CancellationTokenSource();
        _queue.Completed += OnCompleted;
        _ = RunAsync(_loop.Token);
    }

    public void Stop()
    {
        _queue.Completed -= OnCompleted;
        _loop?.Cancel();
        _loop = null;
        _failures = Array.Empty<PrintFailureDto>();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => Stop();

    public async Task RefreshAsync()
    {
        try
        {
            var result = await _api.GetFailuresAsync();
            if (result?.Success == true && result.Data is { } list)
            {
                _failures = list;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not read the failed prints from the server");
        }
    }

    public async Task RetryServerOnlyAsync()
    {
        foreach (var failure in ServerOnly().GroupBy(f => (f.DocumentType, f.DocumentId)).Select(g => g.First()))
        {
            await _printer.PrintAsync(failure.DocumentType, failure.DocumentId);
        }

        _ = RefreshLaterAsync();
    }

    private List<PrintFailureDto> ServerOnly()
    {
        var inQueue = _queue.Failed.Select(f => f.Job.PrintLogId).OfType<long>().ToHashSet();
        return _failures.Where(f => !inQueue.Contains(f.PrintLogId)).ToList();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RefreshAsync();
            using var timer = new PeriodicTimer(Every);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                await RefreshAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped (sign-out).
        }
    }

    private void OnCompleted(object? sender, PrintOutcome outcome) => _ = RefreshLaterAsync();

    // The terminal reports a copy's result to the server in the background; give that report a moment before asking again.
    private async Task RefreshLaterAsync()
    {
        await Task.Delay(AfterJob);
        await RefreshAsync();
    }
}
