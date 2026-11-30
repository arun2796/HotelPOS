using HotelPOS.Application.Features.Reservations;

namespace HotelPOS.Api.Hosting;

// Sweeps booked reservations that have exceeded the configurable grace window (ReservationGraceMinutes) and releases
// their Reserved chairs back to Free while notifying connected terminals via SignalR.
public sealed class ReservationAutoReleaseService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ReservationAutoReleaseService> _logger;

    public ReservationAutoReleaseService(IServiceScopeFactory scopes, ILogger<ReservationAutoReleaseService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var released = await scope.ServiceProvider
                    .GetRequiredService<ChairReservationSync>()
                    .ProcessOverdueReservationsAsync(stoppingToken, immediatePublish: true);
                if (released > 0)
                {
                    _logger.LogInformation("Auto-released {Count} overdue reservations", released);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Reservation grace-time auto-release check failed; will retry on next tick");
            }
        }
    }
}
