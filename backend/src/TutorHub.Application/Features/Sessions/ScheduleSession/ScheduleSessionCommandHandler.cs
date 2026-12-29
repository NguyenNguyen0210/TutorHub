using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reminders;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Sessions.ScheduleSession;

public class ScheduleSessionCommandHandler : IRequestHandler<ScheduleSessionCommand, SessionDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;
    private readonly SessionSchedulePolicy _policy;

    public ScheduleSessionCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock,
        SessionSchedulePolicy policy)
    {
        _notifications = notifications;
        _context = context;
        _currentUserService = currentUserService;
        _clock = clock;
        _policy = policy;
    }

    public async Task<SessionDto> Handle(ScheduleSessionCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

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

        // 3. Validate status & minimum notice.
        if (session.Status != SessionStatus.Unscheduled && session.Status != SessionStatus.Scheduled)
        {
            throw new ConflictException($"Cannot schedule session in '{session.Status}' status.");
        }

        _policy.RequireMinimumNotice(request.StartAt, request.EndAt, "scheduled");

        var previousStartAt = session.StartAt;
        var previousEndAt = session.EndAt;
        if (session.Status == SessionStatus.Scheduled && previousStartAt.HasValue && previousEndAt.HasValue)
        {
            _policy.RequireMinimumNotice(previousStartAt.Value, previousEndAt.Value, "rescheduled");
        }

        // 4a. Overlap with the tutor's other Scheduled sessions in range (half-open [Start, End)).
        var tutorOverlap = await _context.Sessions
            .AsNoTracking()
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

        // 4b. Overlap with the student's other Scheduled sessions in range (RM9).
        var studentOverlap = await _context.Sessions
            .AsNoTracking()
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

        // 5. Domain state transition (direct tutor schedule / reschedule).
        var now = _clock.UtcNow;
        try
        {
            if (session.Status == SessionStatus.Unscheduled)
            {
                session.Schedule(request.StartAt, request.EndAt, now);
            }
            else
            {
                session.Reschedule(request.StartAt, request.EndAt, now);
            }
        }
        catch (InvalidOperationException ex)
        {
            throw new ConflictException(ex.Message);
        }

        if (previousStartAt.HasValue)
            await ReminderSchedulingService.CancelPendingAsync(_context, [session.Id], cancellationToken);
        ReminderSchedulingService.ScheduleClass(_context, session.Id, request.StartAt, now);

        IReadOnlyList<NotificationMessage> messages;
        if (previousStartAt.HasValue && previousEndAt.HasValue)
        {
            messages = await _notifications.CreateAsync(new SessionRescheduledNotice(
                session.Id, session.EnrollmentId,
                session.Enrollment.StudentProfile.UserId, session.Enrollment.TutorProfile.UserId,
                previousStartAt.Value, previousEndAt.Value, request.StartAt, request.EndAt), cancellationToken);
        }
        else
        {
            messages = await _notifications.CreateAsync(new SessionScheduledNotice(
                session.Id, session.EnrollmentId,
                session.Enrollment.StudentProfile.UserId, session.Enrollment.TutorProfile.UserId,
                request.StartAt, request.EndAt), cancellationToken);
        }

        await _context.SaveChangesAsync(cancellationToken);
        await _notifications.SendAsync(messages, cancellationToken);

        return SessionMapper.ToDto(session);
    }
}
