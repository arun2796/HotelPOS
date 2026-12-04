using HotelPOS.Application.Features.Kitchen.Commands;
using MediatR;

namespace HotelPOS.Api.Hosting;

// Once a minute: Ready food nobody has collected for Kitchen.PickupReminderMinutes re-pings the waiter and the managers (KIT-008).
public sealed class UncollectedTicketReminderService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<UncollectedTicketReminderService> _logger;

    public UncollectedTicketReminderService(IServiceScopeFactory scopes, ILogger<UncollectedTicketReminderService> logger)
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
                var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new NotifyUncollectedTicketsCommand(), stoppingToken);
                if (result.IsSuccess && result.Value > 0)
                {
                    _logger.LogInformation("Reminded waiters about {Count} uncollected kitchen tickets", result.Value);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The uncollected ticket reminder failed; will retry on the next tick");
            }
        }
    }
}
