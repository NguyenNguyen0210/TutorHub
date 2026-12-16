using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;

namespace TutorHub.Infrastructure.BackgroundJobs;

public class BookingTimeoutBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BookingTimeoutBackgroundService> _logger;
    private readonly TimeSpan _checkInterval = TimeSpan.FromMinutes(1);

    public BookingTimeoutBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<BookingTimeoutBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var run = new JobRunLog(_logger, TimeProvider.System);
        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["JobName"] = GetType().Name });
        _logger.LogInformation("BookingTimeoutBackgroundService has started.");

        using var timer = new PeriodicTimer(_checkInterval);
        try
        {
            do
            {
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                    run.Start();
                    var processedCount = await sender.Send(new ProcessBookingTimeoutsCommand(), stoppingToken);
                    run.Completed(processedCount);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    run.Failed(ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }

        _logger.LogInformation("BookingTimeoutBackgroundService is stopping.");
    }
}
