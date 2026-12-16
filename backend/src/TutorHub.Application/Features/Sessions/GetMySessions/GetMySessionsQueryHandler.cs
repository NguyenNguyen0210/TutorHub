using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Sessions.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Sessions.GetMySessions;

public class GetMySessionsQueryHandler : IRequestHandler<GetMySessionsQuery, IReadOnlyList<SessionCalendarDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMySessionsQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<IReadOnlyList<SessionCalendarDto>> Handle(GetMySessionsQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        // 1. Validate date range window
        if (request.FromDate.HasValue != request.ToDate.HasValue)
        {
            throw new BadRequestException("FromDate and ToDate must either both be provided or both omitted.");
        }

        if (request.FromDate.HasValue && request.ToDate.HasValue && request.FromDate.Value >= request.ToDate.Value)
        {
            throw new BadRequestException("FromDate must be strictly earlier than ToDate.");
        }

        // 2. Query with direct LINQ Projection
        var query = _context.Sessions.AsNoTracking();

        if (role == UserRole.Student)
        {
            query = query.Where(s => s.Enrollment.StudentProfile.UserId == userId);
        }
        else if (role == UserRole.Tutor)
        {
            query = query.Where(s => s.Enrollment.TutorProfile.UserId == userId);
        }

        if (request.Status.HasValue)
        {
            query = query.Where(s => s.Status == request.Status.Value);
        }

        if (request.FromDate.HasValue && request.ToDate.HasValue)
        {
            // Intersection Date Range: [FromDate, ToDate)
            query = query.Where(s => s.StartAt != null && s.EndAt != null &&
                                     s.StartAt < request.ToDate.Value &&
                                     s.EndAt > request.FromDate.Value);
        }

        return await query
            .OrderBy(s => s.StartAt ?? DateTime.MaxValue)
            .ThenBy(s => s.SessionNumber)
            .Select(s => new SessionCalendarDto(
                s.Id,
                s.EnrollmentId,
                s.SessionNumber,
                s.Enrollment.Subject.Name,
                s.Enrollment.StudentProfile.User.FullName,
                s.Enrollment.TutorProfile.User.FullName,
                s.StartAt,
                s.EndAt,
                s.Enrollment.SessionDurationMinutes,
                s.Status,
                s.GracePeriodEndsAt,
                s.HasIssueReport
            ))
            .ToListAsync(cancellationToken);
    }
}
