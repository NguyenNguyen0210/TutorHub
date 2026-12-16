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
using TutorHub.Application.Features.Reviews.Common;
using TutorHub.Application.Features.Tutors.Common;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.GetMyProfile;

public class GetMyProfileQueryHandler : IRequestHandler<GetMyProfileQuery, TutorMyProfileDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyProfileQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<TutorMyProfileDto> Handle(GetMyProfileQuery request, CancellationToken cancellationToken)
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
