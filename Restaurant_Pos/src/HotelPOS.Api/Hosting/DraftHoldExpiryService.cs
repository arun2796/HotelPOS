using HotelPOS.Application.Features.Floor.Commands;
using MediatR;

namespace HotelPOS.Api.Hosting;

// Once a minute: an unsent draft that has held chairs longer than Floor.DraftHoldMinutes since its last change gives them up
// (an empty draft is cancelled), so a waiter whose phone died does not block chairs and a bill letter for ever (BD-02, FLR-012).
public sealed class DraftHoldExpiryService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<DraftHoldExpiryService> _logger;

    public DraftHoldExpiryService(IServiceScopeFactory scopes, ILogger<DraftHoldExpiryService> logger)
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
                var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ExpireDraftHoldsCommand(), stoppingToken);
                if (result.IsSuccess && result.Value > 0)
                {
                    _logger.LogInformation("Released the chairs of {Count} abandoned drafts", result.Value);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The draft hold expiry check failed; will retry on the next tick");
            }
        }
    }
}
