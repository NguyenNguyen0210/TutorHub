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

namespace TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;

public class ScheduleSessionsBatchHandler : IRequestHandler<ScheduleSessionsBatchCommand, IReadOnlyList<SessionDto>>
{
    private readonly ITransactionLock _transactionLock;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ISessionSchedulePolicy _policy;
    private readonly IClock _clock;

    public ScheduleSessionsBatchHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock,
        ISessionSchedulePolicy policy,
        ITransactionLock transactionLock)
    {
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
        _context = context;
        _currentUserService = currentUserService;
        _policy = policy;
        _clock = clock;
    }

    public async Task<IReadOnlyList<SessionDto>> Handle(ScheduleSessionsBatchCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        // Pass 1: lock ALL target sessions in deterministic ORDER BY Id in a single query.
        var ids = request.Items.Select(i => i.SessionId).ToList();
        var sortedIds = ids.Distinct().OrderBy(id => id).ToArray();

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _transactionLock.LockRowAsync(_context,
            $"SELECT 1 FROM \"Sessions\" WHERE \"Id\" = ANY({sortedIds}) ORDER BY \"Id\" FOR UPDATE",
            cancellationToken);

        var sessions = await _context.Sessions
            .Include(s => s.Enrollment).ThenInclude(e => e.StudentProfile)
            .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile).ThenInclude(t => t.User)
            .Where(s => ids.Contains(s.Id))
            .ToListAsync(cancellationToken);
        var byId = sessions.ToDictionary(s => s.Id);

        foreach (var item in request.Items)
        {
            if (!byId.TryGetValue(item.SessionId, out var session))
            {
                throw new NotFoundException("Session", item.SessionId);
            }

            if (session.Status != SessionStatus.Unscheduled)
            {
                throw new ConflictException($"Cannot schedule session in '{session.Status}' status.");
            }

            if (session.Enrollment.Status != EnrollmentStatus.Active)
            {
                throw new BadRequestException("Cannot schedule sessions for an inactive or cancelled enrollment.");
            }

            if (session.Enrollment.TutorProfile.UserId != userId)
            {
                throw new ForbiddenException("Only the tutor can schedule this session.");
            }

            _policy.RequireDuration(item.StartAt, item.EndAt, session.Enrollment.SessionDurationMinutes);
        }

        var tutorProfileIds = sessions.Select(s => s.Enrollment.TutorProfileId).Distinct().ToList();
        var studentProfileIds = sessions.Select(s => s.Enrollment.StudentProfileId).Distinct().ToList();

        try
        {
            await _transactionLock.AcquireManyAsync(_context,
                tutorProfileIds.Select(id => $"schedule:tutor:{id:D}")
                    .Concat(studentProfileIds.Select(id => $"schedule:student:{id:D}")),
                cancellationToken);

            // Validate minimum notice AFTER acquiring all locks so lock wait cannot bypass notice bounds.
            foreach (var item in request.Items)
            {
                _policy.RequireSchedulable(item.StartAt, item.EndAt);
            }

            // Overlap against the tutor's other Scheduled sessions (single query, batch ids excluded).
            var rangeStart = request.Items.Min(i => i.StartAt);
            var rangeEnd = request.Items.Max(i => i.EndAt);
            var dbScheduled = await _context.Sessions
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

            // Intra-batch pairwise overlap (all items are tutor-owned by now).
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
                _context.AddOutboxMessage(new SessionScheduledEvent(
                    session.Id,
                    session.EnrollmentId,
                    session.Enrollment.StudentProfile.UserId,
                    session.Enrollment.TutorProfile.UserId,
                    item.StartAt,
                    item.EndAt));
                if (item.StartAt > now.AddHours(24))
                {
                    _context.AddOutboxMessage(new SessionReminderDueEvent(
                        session.Id,
                        session.EnrollmentId,
                        session.Enrollment.StudentProfile.UserId,
                        session.Enrollment.TutorProfile.UserId,
                        item.StartAt), scheduledAt: item.StartAt.AddHours(-24));
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        return SessionMapper.ToOrderedList(request.Items.Select(i => byId[i.SessionId]));
    }
}
