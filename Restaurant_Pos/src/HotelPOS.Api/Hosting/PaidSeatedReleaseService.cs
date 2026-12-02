using HotelPOS.Application.Features.Floor.Commands;
using MediatR;

namespace HotelPOS.Api.Hosting;

// Once a minute: a paid group that has sat longer than Floor.PaidSeatedReleaseMinutes is treated as departed, so its chairs
// (PaidSeated) do not stay blocked when nobody presses "Mark departed" (BD-01).
public sealed class PaidSeatedReleaseService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PaidSeatedReleaseService> _logger;

    public PaidSeatedReleaseService(IServiceScopeFactory scopes, ILogger<PaidSeatedReleaseService> logger)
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
                var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ReleasePaidSeatedGroupsCommand(), stoppingToken);
                if (result.IsSuccess && result.Value > 0)
                {
                    _logger.LogInformation("Released {Count} paid groups that had stayed seated past the release time", result.Value);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The paid-seated release check failed; will retry on the next tick");
            }
        }
    }
}
