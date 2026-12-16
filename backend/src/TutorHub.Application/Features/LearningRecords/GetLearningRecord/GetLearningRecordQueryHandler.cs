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
using TutorHub.Application.Features.LearningRecords.DTOs;

namespace TutorHub.Application.Features.LearningRecords.GetLearningRecord;

public class GetLearningRecordQueryHandler : IRequestHandler<GetLearningRecordQuery, LearningRecordDto?>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetLearningRecordQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<LearningRecordDto?> Handle(GetLearningRecordQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        var session = await _context.Sessions
            .Include(s => s.Enrollment).ThenInclude(e => e.StudentProfile)
            .Include(s => s.Enrollment).ThenInclude(e => e.TutorProfile)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == request.SessionId, cancellationToken);

        if (session == null)
        {
            throw new NotFoundException("Session", request.SessionId);
        }

        // student, tutor participant or admin read-only.
        if (role != Domain.Enums.UserRole.Admin &&
            session.Enrollment.StudentProfile.UserId != userId &&
            session.Enrollment.TutorProfile.UserId != userId)
        {
            throw new ForbiddenException("You do not have permission to view this learning record.");
        }

        var record = await _context.LearningRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.SessionId == request.SessionId, cancellationToken);

        if (record == null)
        {
            return null;
        }

        return new LearningRecordDto(
            Id: record.Id,
            SessionId: record.SessionId,
            TutorProfileId: record.TutorProfileId,
            Content: record.Content,
            CreatedAt: record.CreatedAt
        );
    }
}
