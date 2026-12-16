using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Tutors.Common;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Tutors.UpdateMySubjects;

public class UpdateMySubjectsCommandHandler : IRequestHandler<UpdateMySubjectsCommand, IReadOnlyList<TutorSubjectDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ITutorProfileCacheService _tutorCache;

    public UpdateMySubjectsCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        ITutorProfileCacheService? tutorCache = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _tutorCache = tutorCache ?? NoOpTutorProfileCacheService.Instance;
    }

    public async Task<IReadOnlyList<TutorSubjectDto>> Handle(UpdateMySubjectsCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var tutor = await _context.TutorProfiles
            .Include(t => t.TutorSubjects)
            .FirstOrDefaultAsync(t => t.UserId == userId, cancellationToken);

        if (tutor == null)
        {
            await TutorOnboarding.EnsureApprovedAsync(_context, userId, cancellationToken);
            throw new NotFoundException("Tutor profile not found for this user account.");
        }

        // Validate that all subject IDs exist in the system
        var requestedSubjectIds = request.Subjects.Select(s => s.SubjectId).Distinct().ToList();
        var existingSubjects = await _context.Subjects
            .Where(s => requestedSubjectIds.Contains(s.Id) && s.IsActive)
            .ToListAsync(cancellationToken);

        var existingSubjectIds = existingSubjects.Select(s => s.Id).ToHashSet();
        var invalidSubjectIds = requestedSubjectIds.Where(id => !existingSubjectIds.Contains(id)).ToList();

        if (invalidSubjectIds.Any())
        {
            throw new BadRequestException($"The following subject IDs are invalid or inactive: {string.Join(", ", invalidSubjectIds)}");
        }

        // Synchronize tutor subjects
        var existingTutorSubjectsMap = tutor.TutorSubjects.ToDictionary(ts => ts.SubjectId);

        foreach (var item in request.Subjects)
        {
            if (existingTutorSubjectsMap.TryGetValue(item.SubjectId, out var existingTs))
            {
                existingTs.IsActive = item.IsActive;
            }
            else
            {
                var newTs = new TutorSubject
                {
                    Id = Guid.NewGuid(),
                    TutorProfileId = tutor.Id,
                    SubjectId = item.SubjectId,
                    IsActive = item.IsActive
                };
                _context.TutorSubjects.Add(newTs);
            }
        }

        // Remove subjects not included in the request
        var requestedIdsSet = request.Subjects.Select(s => s.SubjectId).ToHashSet();
        var subjectsToRemove = tutor.TutorSubjects.Where(ts => !requestedIdsSet.Contains(ts.SubjectId)).ToList();
        foreach (var toRemove in subjectsToRemove)
        {
            _context.TutorSubjects.Remove(toRemove);
        }

        await _context.SaveChangesAsync(cancellationToken);
        await _tutorCache.InvalidateTutorProfileAsync(tutor.Id, cancellationToken);

        // Fetch refreshed subjects with metadata
        var updatedSubjects = await _context.TutorSubjects
            .Include(ts => ts.Subject)
                .ThenInclude(s => s.Category)
            .Where(ts => ts.TutorProfileId == tutor.Id)
            .ToListAsync(cancellationToken);

        return updatedSubjects
            .Select(ts => TutorSubjectMapper.ToDto(ts))
            .ToList();
    }
}
