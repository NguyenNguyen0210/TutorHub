using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Bookings.ProcessBookingTimeouts;

public class ProcessBookingTimeoutsCommandHandler : IRequestHandler<ProcessBookingTimeoutsCommand, int>
{
    // Bounds one run so a large backlog cannot hold row locks across thousands of rows in one statement.
    private const int MaxBookingsPerRun = 50;

    private readonly IAppDbContext _context;
    private readonly ILogger<ProcessBookingTimeoutsCommandHandler> _logger;
    private readonly IClock _clock;

    public ProcessBookingTimeoutsCommandHandler(
        IAppDbContext context,
        ILogger<ProcessBookingTimeoutsCommandHandler> logger,
        IClock clock)
    {
        _context = context;
        _logger = logger;
        _clock = clock;
    }

    public async Task<int> Handle(ProcessBookingTimeoutsCommand request, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        // Conditional set-based update via EF Core ExecuteUpdateAsync:
        // - Mirrors Booking.Expire(now) (Status, CancelledBy, CancellationReason, CancelledAt).
        // - Keeps payment Transactions untouched so late gateway callbacks remain traceable.
        // - Under PostgreSQL Read Committed, the WHERE predicate is re-evaluated after waiting
        //   on any concurrent Payment/Cancel transaction, so Paid/Cancelled rows are never overwritten.
        var batchIds = _context.Bookings
            .Where(b => b.Status == BookingStatus.Holding &&
                        b.HoldingExpiresAt.HasValue &&
                        b.HoldingExpiresAt.Value <= now)
            .OrderBy(b => b.HoldingExpiresAt)
            .Select(b => b.Id)
            .Take(MaxBookingsPerRun);

        var processedCount = await _context.Bookings
            .Where(b => batchIds.Contains(b.Id) &&
                        b.Status == BookingStatus.Holding &&
                        b.HoldingExpiresAt.HasValue &&
                        b.HoldingExpiresAt.Value <= now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(b => b.Status, BookingStatus.Expired)
                .SetProperty(b => b.CancelledBy, CancelledBy.System)
                .SetProperty(b => b.CancellationReason, "HoldingExpired")
                .SetProperty(b => b.CancelledAt, now),
                cancellationToken);

        if (processedCount > 0)
        {
            _logger.LogInformation("Successfully processed {Count} expired bookings.", processedCount);
        }

        return processedCount;
    }
}
