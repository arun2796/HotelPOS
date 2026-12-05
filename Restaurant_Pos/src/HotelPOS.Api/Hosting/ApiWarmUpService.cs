using HotelPOS.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace HotelPOS.Api.Hosting;

// Once, right after the API has started listening: runs a few small read-only queries on the hot tables through
// several connections at once and hashes one throw-away password. That builds the EF model and the query pipeline,
// JITs the materialisers and password hasher, and opens the pool's connections, so the first screens staff open are
// not the ones that pay for it (24 §4.5: first call 40-190 ms, cold burst p95 up to 0.8 s). Failures are only logged.
// Not run in the "Testing" environment, where it would hold connections open while a test database is dropped.
public sealed class ApiWarmUpService : BackgroundService
{
    private const int Connections = 4;
    private readonly IServiceScopeFactory _scopes;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<ApiWarmUpService> _logger;

    public ApiWarmUpService(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, IHostEnvironment environment, ILogger<ApiWarmUpService> logger)
    {
        _scopes = scopes;
        _lifetime = lifetime;
        _environment = environment;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_environment.IsEnvironment("Testing"))
        {
            return;
        }

        try
        {
            var started = new TaskCompletionSource();
            await using (_lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
            await using (stoppingToken.Register(() => started.TrySetCanceled()))
            {
                await started.Task;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            await Task.WhenAll(Enumerable.Range(0, Connections).Select(i => WarmAsync(i == 0, stoppingToken)));
            _logger.LogInformation("API warm-up finished in {ElapsedMs} ms", watch.ElapsedMilliseconds);

            // The first Excel export of the day paid ~4.5-5.9 s for ClosedXML's start-up (fonts, styles, JIT) and the first
            // PDF ~0.65 s (perf runs of 2026-12-05). Build one throw-away workbook and PDF here, off the request path.
            watch.Restart();
            await Task.Run(() => WarmDocuments(), stoppingToken);
            _logger.LogInformation("Document warm-up finished in {ElapsedMs} ms", watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "API warm-up failed; the first requests will be slower, nothing else is affected");
        }
    }

    private void WarmDocuments()
    {
        using var scope = _scopes.CreateScope();
        var table = new ReportTable
        {
            Title = "Warm-up",
            Columns = new[]
            {
                new ReportTableColumn("Day", ReportCellKind.Date, false),
                new ReportTableColumn("Item", ReportCellKind.Text, false),
                new ReportTableColumn("Qty", ReportCellKind.Integer, true),
                new ReportTableColumn("Amount", ReportCellKind.Money, true),
            },
            Rows = new[] { new object?[] { DateOnly.FromDateTime(DateTime.Today), "Idli", 4L, 165m } },
            Totals = new object?[] { "Total", null, 4L, 165m },
            GeneratedAtLocal = DateTime.Now,
        };
        var letterhead = new Letterhead { RestaurantName = "Warm-up" };
        scope.ServiceProvider.GetService<IExcelExporter>()?.Report(table, letterhead);
        scope.ServiceProvider.GetService<IPdfRenderer>()?.Report(table, letterhead);
    }

    private async Task WarmAsync(bool hashPassword, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        await db.MenuItems.AsNoTracking().OrderBy(m => m.Id).Take(5).ToListAsync(cancellationToken);
        await db.Categories.AsNoTracking().Take(5).ToListAsync(cancellationToken);
        await db.Tables.AsNoTracking().Take(5).ToListAsync(cancellationToken);
        await db.Sections.AsNoTracking().Take(5).ToListAsync(cancellationToken);
        await db.Orders.AsNoTracking().OrderByDescending(o => o.Id).Take(1).Include(o => o.Items).ToListAsync(cancellationToken);
        await db.Bills.AsNoTracking().OrderByDescending(b => b.Id).Take(1).Include(b => b.Payments).ToListAsync(cancellationToken);
        await db.KitchenOrders.AsNoTracking().OrderByDescending(k => k.Id).Take(1).Include(k => k.Items).ToListAsync(cancellationToken);
        await db.PaymentMethods.AsNoTracking().Take(5).ToListAsync(cancellationToken);
        await db.Settings.AsNoTracking().Take(5).ToListAsync(cancellationToken);
        await db.Users.AsNoTracking().Take(1).ToListAsync(cancellationToken);
        await db.InvoiceCounters.AsNoTracking().Take(1).ToListAsync(cancellationToken);
        if (hashPassword)
        {
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
            hasher.Verify(hasher.Hash("warm-up"), "warm-up");
        }
    }
}
