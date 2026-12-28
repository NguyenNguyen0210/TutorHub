using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;

namespace TutorHub.Infrastructure.BackgroundJobs;

public class BookingTimeoutBackgroundService : PeriodicBackgroundJob
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;

    public BookingTimeoutBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<BookingTimeoutBackgroundService> logger)
        : base(logger, CheckInterval)
    {
        _scopeFactory = scopeFactory;
    }

    protected override async Task<int> RunBatchAsync(CancellationToken stoppingToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        return await sender.Send(new ProcessBookingTimeoutsCommand(), stoppingToken);
    }
}
