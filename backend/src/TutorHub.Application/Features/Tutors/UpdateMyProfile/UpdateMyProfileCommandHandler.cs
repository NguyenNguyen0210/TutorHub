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
using TutorHub.Application.Features.Reviews.Common;
using TutorHub.Application.Features.Tutors.Common;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.UpdateMyProfile;

public class UpdateMyProfileCommandHandler : IRequestHandler<UpdateMyProfileCommand, TutorMyProfileDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ITutorProfileCacheService _tutorCache;
    private readonly IServiceDetailCacheService _serviceCache;

    public UpdateMyProfileCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        ITutorProfileCacheService? tutorCache = null,
        IServiceDetailCacheService? serviceCache = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _tutorCache = tutorCache ?? NoOpTutorProfileCacheService.Instance;
        _serviceCache = serviceCache ?? NoOpServiceDetailCacheService.Instance;
    }

    public async Task<TutorMyProfileDto> Handle(UpdateMyProfileCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var tutor = await _context.TutorProfiles
            .Include(t => t.User)
            .Include(t => t.TutorSubjects)
                .ThenInclude(ts => ts.Subject)
                    .ThenInclude(s => s.Category)
            .FirstOrDefaultAsync(t => t.UserId == userId, cancellationToken);

        if (tutor == null)
        {
            await TutorOnboarding.EnsureApprovedAsync(_context, userId, cancellationToken);
            throw new NotFoundException("Tutor profile not found for this user account.");
        }

        var isApproved = await _context.TutorApplications
            .AnyAsync(a => a.UserId == userId && a.Status == TutorApplicationStatus.Approved, cancellationToken);

        if (!isApproved)
        {
            throw new BadRequestException("Your Tutor application is not yet approved. You cannot update profile until approved.");
        }

        // Patch User fields
        if (!string.IsNullOrWhiteSpace(request.FullName))
        {
            tutor.User.FullName = request.FullName.Trim();
        }

        if (request.Phone != null)
        {
            tutor.User.Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        }

        if (request.AvatarUrl != null)
        {
            tutor.User.AvatarUrl = string.IsNullOrWhiteSpace(request.AvatarUrl) ? null : request.AvatarUrl.Trim();
        }

        // Patch Tutor Profile fields
        if (request.Bio != null)
        {
            tutor.Bio = request.Bio.Trim();
        }

        if (request.Education != null)
        {
            tutor.Education = request.Education.Trim();
        }

        if (request.ExperienceYears.HasValue)
        {
            tutor.ExperienceYears = request.ExperienceYears.Value;
        }

        await _context.SaveChangesAsync(cancellationToken);
        await TutorCacheInvalidation.InvalidateTutorAndServicesAsync(
            _context, _tutorCache, _serviceCache, tutor.Id, cancellationToken);

        var latestApplication = await _context.TutorApplications
            .AsNoTracking()
            .Where(a => a.UserId == userId)
            .OrderBy(a =>
                a.Status == TutorApplicationStatus.Approved ? 0 :
                a.Status == TutorApplicationStatus.Pending ? 1 : 2)
            .ThenByDescending(a => a.SubmittedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var subjects = tutor.TutorSubjects
            .Select(ts => TutorSubjectMapper.ToDto(ts))
            .ToList();

        var (ratingAvg, totalReviews) = await _context.GetTutorRatingAsync(tutor.Id, cancellationToken);

        return new TutorMyProfileDto(
            ProfileId: tutor.Id,
            UserId: tutor.UserId,
            FullName: tutor.User.FullName,
            Email: tutor.User.Email,
            Phone: tutor.User.Phone,
            AvatarUrl: tutor.User.AvatarUrl,
            Bio: tutor.Bio,
            Education: tutor.Education,
            ExperienceYears: tutor.ExperienceYears,
            RatingAvg: ratingAvg,
            TotalReviews: totalReviews,
            Subjects: subjects,
            ApplicationStatus: latestApplication?.Status.ToString(),
            ApplicationRejectionReason: latestApplication?.RejectionReason
        );
    }
}
