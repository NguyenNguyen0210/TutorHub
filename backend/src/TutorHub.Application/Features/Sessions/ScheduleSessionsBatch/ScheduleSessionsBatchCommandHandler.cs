using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reminders;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;

public class ScheduleSessionsBatchHandler : IRequestHandler<ScheduleSessionsBatchCommand, IReadOnlyList<SessionDto>>
{
    private readonly NotificationService _notifications;
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly SessionSchedulePolicy _policy;
    private readonly IClock _clock;

    public ScheduleSessionsBatchHandler(
        NotificationService notifications,
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock,
        SessionSchedulePolicy policy,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _notifications = notifications;
        _context = context;
        _currentUserService = currentUserService;
        _policy = policy;
        _clock = clock;
    }

    public async Task<IReadOnlyList<SessionDto>> Handle(ScheduleSessionsBatchCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var ids = request.Items.Select(i => i.SessionId).Distinct().ToList();
        if (ids.Count == 0)
        {
            return Array.Empty<SessionDto>();
        }

        await using var transaction = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        var messages = new List<NotificationMessage>();
        Dictionary<Guid, Domain.Entities.Session> byId;

        try
        {
            // Lock order (identical to ScheduleSession):
            // 1. Target Sessions (ORDER BY Id) -> 2. StudentProfiles (ORDER BY Id) -> 3. TutorProfiles (ORDER BY Id).
            await SessionSchedulingLockHelper.LockSessionsAsync(
                _context, _transactionLock, ids, cancellationToken);

            var sessions = await _context.Sessions
                .Include(s => s.Enrollment).ThenInclude(e => e.StudentProfile)
                .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(t => t.User)
                .Where(s => ids.Contains(s.Id))
                .ToListAsync(cancellationToken);
            byId = sessions.ToDictionary(s => s.Id);

            foreach (var item in request.Items)
            {
                if (!byId.TryGetValue(item.SessionId, out var session))
                {
                    throw new NotFoundException("Session", item.SessionId);
                }

                if (session.Enrollment.TutorProfile.UserId != userId)
                {
                    throw new ForbiddenException("Only the tutor can schedule this session.");
                }

                if (session.Enrollment.Status != EnrollmentStatus.Active)
                {
                    throw new BadRequestException("Cannot schedule sessions for an inactive or cancelled enrollment.");
                }

                _policy.RequireDuration(item.StartAt, item.EndAt, session.Enrollment.SessionDurationMinutes);
            }

            var studentProfileIds = sessions.Select(s => s.Enrollment.StudentProfileId).Distinct().ToList();
            var tutorProfileIds = sessions.Select(s => s.Enrollment.TutorProfileId).Distinct().ToList();

            await SessionSchedulingLockHelper.LockProfilesAsync(
                _context, _transactionLock, studentProfileIds, tutorProfileIds, cancellationToken);

            // Validate session status & minimum notice AFTER acquiring all locks.
            foreach (var item in request.Items)
            {
                var session = byId[item.SessionId];
                if (session.Status != SessionStatus.Unscheduled)
                {
                    throw new ConflictException($"Cannot schedule session in '{session.Status}' status.");
                }

                _policy.RequireMinimumNotice(item.StartAt, item.EndAt, "scheduled");
            }

            // Overlap against the tutor's other Scheduled sessions (single query, batch ids excluded).
            var rangeStart = request.Items.Min(i => i.StartAt);
            var rangeEnd = request.Items.Max(i => i.EndAt);
            var dbScheduled = await _context.Sessions
                .AsNoTracking()
                .Where(s => !ids.Contains(s.Id) &&
                            tutorProfileIds.Contains(s.Enrollment.TutorProfileId) &&
                            s.Status == SessionStatus.Scheduled &&
                            s.StartAt.HasValue &&
                            s.EndAt.HasValue &&
                            s.StartAt < rangeEnd && rangeStart < s.EndAt)
                .Select(s => new
                {
                    TutorProfileId = s.Enrollment.TutorProfileId,
                    StartAt = s.StartAt!.Value,
                    EndAt = s.EndAt!.Value
                })
                .ToListAsync(cancellationToken);

            foreach (var item in request.Items)
            {
                var tutorId = byId[item.SessionId].Enrollment.TutorProfileId;
                var hasTutorOverlap = dbScheduled.Any(s =>
                    s.TutorProfileId == tutorId &&
                    s.StartAt < item.EndAt && item.StartAt < s.EndAt);

                if (hasTutorOverlap)
                {
                    throw new ConflictException("The new time overlaps another scheduled session.");
                }
            }

            var dbStudentScheduled = await _context.Sessions
                .AsNoTracking()
                .Where(s => !ids.Contains(s.Id) &&
                            studentProfileIds.Contains(s.Enrollment.StudentProfileId) &&
                            s.Status == SessionStatus.Scheduled &&
                            s.StartAt.HasValue &&
                            s.EndAt.HasValue &&
                            s.StartAt < rangeEnd && rangeStart < s.EndAt)
                .Select(s => new
                {
                    StudentProfileId = s.Enrollment.StudentProfileId,
                    StartAt = s.StartAt!.Value,
                    EndAt = s.EndAt!.Value
                })
                .ToListAsync(cancellationToken);

            foreach (var item in request.Items)
            {
                var studentId = byId[item.SessionId].Enrollment.StudentProfileId;
                var hasStudentOverlap = dbStudentScheduled.Any(s =>
                    s.StudentProfileId == studentId &&
                    s.StartAt < item.EndAt && item.StartAt < s.EndAt);

                if (hasStudentOverlap)
                {
                    throw new ConflictException("The student already has another session scheduled during this time slot.");
                }
            }

            // Intra-batch pairwise overlap (half-open [Start, End) so adjacent sessions are valid).
            for (var i = 0; i < request.Items.Count; i++)
            {
                for (var j = i + 1; j < request.Items.Count; j++)
                {
                    var a = request.Items[i];
                    var b = request.Items[j];
                    if (a.StartAt < b.EndAt && b.StartAt < a.EndAt)
                    {
                        throw new ConflictException("Two sessions in the batch overlap each other.");
                    }
                }
            }

            // Pass 2: apply everything, then persist once — no partial save.
            var now = _clock.UtcNow;
            foreach (var item in request.Items)
            {
                var session = byId[item.SessionId];
                session.Schedule(item.StartAt, item.EndAt, now);
                ReminderSchedulingService.ScheduleClass(_context, session.Id, item.StartAt, now);
                messages.AddRange(await _notifications.CreateAsync(new SessionScheduledNotice(
                    session.Id,
                    session.EnrollmentId,
                    session.Enrollment.StudentProfile.UserId,
                    session.Enrollment.TutorProfile.UserId,
                    item.StartAt,
                    item.EndAt), cancellationToken));
            }

            await _context.SaveChangesAsync(cancellationToken);
            if (transaction != null)
                await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            if (transaction != null)
                await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        await _notifications.SendAsync(messages, cancellationToken);

        return SessionMapper.ToOrderedList(request.Items.Select(i => byId[i.SessionId]));
    }
}
