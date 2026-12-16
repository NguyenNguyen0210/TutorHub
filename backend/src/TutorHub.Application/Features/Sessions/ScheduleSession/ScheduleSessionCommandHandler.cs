using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Events;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Sessions.ScheduleSession;

public class ScheduleSessionCommandHandler : IRequestHandler<ScheduleSessionCommand, SessionDto>
{
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;
    private readonly ISessionSchedulePolicy _policy;

    public ScheduleSessionCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock,
        ISessionSchedulePolicy policy,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _currentUserService = currentUserService;
        _clock = clock;
        _policy = policy;
    }

    public async Task<SessionDto> Handle(ScheduleSessionCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = {request.SessionId} FOR UPDATE", cancellationToken);

        var session = await _context.Sessions
            .Include(s => s.Enrollment).ThenInclude(e => e.StudentProfile)
            .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(t => t.User)
            .FirstOrDefaultAsync(s => s.Id == request.SessionId, cancellationToken);

        if (session == null)
        {
            throw new NotFoundException("Session", request.SessionId);
        }

        // 1. Tutor-only ownership check.
        if (session.Enrollment.TutorProfile.UserId != userId)
        {
            throw new ForbiddenException("Only the tutor can schedule this session.");
        }

        // 2. Validate Enrollment state & exact package duration.
        if (session.Enrollment.Status != EnrollmentStatus.Active)
        {
            throw new BadRequestException("Cannot schedule sessions for an inactive or cancelled enrollment.");
        }

        _policy.RequireDuration(request.StartAt, request.EndAt, session.Enrollment.SessionDurationMinutes);

        var tutorProfileId = session.Enrollment.TutorProfileId;
        var studentId = session.Enrollment.StudentProfileId;

        try
        {
            // 3. Acquire sorted advisory locks for both Tutor and Student before time-sensitive & overlap checks.
            await _transactionLock.AcquireManyAsync(_context,
                new[] { $"schedule:tutor:{tutorProfileId:D}", $"schedule:student:{studentId:D}" },
                cancellationToken);

            // 4. Validate minimum notice AFTER acquiring all locks so lock wait cannot bypass notice bounds.
            _policy.RequireSchedulable(request.StartAt, request.EndAt);

            var previousStartAt = session.StartAt;
            var previousEndAt = session.EndAt;
            if (session.Status == SessionStatus.Scheduled && previousStartAt.HasValue && previousEndAt.HasValue)
            {
                _policy.RequireMinimumNotice(previousStartAt.Value, previousEndAt.Value, "rescheduled");
            }

            // 5a. Overlap with the tutor's other Scheduled sessions in range (half-open [Start, End)).
            var tutorOverlap = await _context.Sessions
                .AnyAsync(s => s.Id != session.Id &&
                               s.Enrollment.TutorProfileId == tutorProfileId &&
                               s.Status == SessionStatus.Scheduled &&
                               s.StartAt.HasValue &&
                               s.EndAt.HasValue &&
                               s.StartAt < request.EndAt && request.StartAt < s.EndAt,
                    cancellationToken);

            if (tutorOverlap)
            {
                throw new ConflictException("The new time overlaps another scheduled session.");
            }

            // 5b. Overlap with the student's other Scheduled sessions in range (RM9).
            var studentOverlap = await _context.Sessions
                .AnyAsync(s => s.Id != session.Id &&
                               s.Enrollment.StudentProfileId == studentId &&
                               s.Status == SessionStatus.Scheduled &&
                               s.StartAt.HasValue &&
                               s.EndAt.HasValue &&
                               s.StartAt < request.EndAt && request.StartAt < s.EndAt,
                    cancellationToken);

            if (studentOverlap)
            {
                throw new ConflictException("The student already has another session scheduled during this time slot.");
            }

            // 6. Domain state transition (direct tutor schedule / reschedule).
            var now = _clock.UtcNow;
            try
            {
                if (session.Status == SessionStatus.Unscheduled)
                {
                    session.Schedule(request.StartAt, request.EndAt, now);
                }
                else if (session.Status == SessionStatus.Scheduled)
                {
                    session.Reschedule(request.StartAt, request.EndAt, now);
                }
                else
                {
                    throw new ConflictException($"Cannot schedule session in '{session.Status}' status.");
                }
            }
            catch (InvalidOperationException ex)
            {
                throw new ConflictException(ex.Message);
            }

            // 7. Enqueue Outbox Message in same DB transaction.
            if (previousStartAt.HasValue && previousEndAt.HasValue)
            {
                _context.AddOutboxMessage(new SessionRescheduledEvent(
                    session.Id, session.EnrollmentId,
                    session.Enrollment.StudentProfile.UserId, session.Enrollment.TutorProfile.UserId,
                    previousStartAt.Value, previousEndAt.Value, request.StartAt, request.EndAt));
            }
            else
            {
                _context.AddOutboxMessage(new SessionScheduledEvent(
                    session.Id, session.EnrollmentId,
                    session.Enrollment.StudentProfile.UserId, session.Enrollment.TutorProfile.UserId,
                    request.StartAt, request.EndAt));
            }

            // Cancel any previous reminder if rescheduled.
            await _context.CancelPendingOutboxMessagesAsync(session.Id, BusinessEventTypes.SessionReminderDue, cancellationToken);

            // Schedule 24h reminder if session is more than 24h in the future.
            if (request.StartAt > now.AddHours(24))
            {
                _context.AddOutboxMessage(new SessionReminderDueEvent(
                    session.Id,
                    session.EnrollmentId,
                    session.Enrollment.StudentProfile.UserId,
                    session.Enrollment.TutorProfile.UserId,
                    request.StartAt), scheduledAt: request.StartAt.AddHours(-24));
            }

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        return SessionMapper.ToDto(session);
    }
}
