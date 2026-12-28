using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.GetTutorById;

public class GetTutorByIdQueryHandler(IAppDbContext db, ICurrentUserService currentUser, IClock? clock = null)
    : IRequestHandler<GetTutorByIdQuery, TutorProfileDto>
{
    public async Task<TutorProfileDto> Handle(GetTutorByIdQuery request, CancellationToken cancellationToken)
    {
        var tutorProfileId = request.TutorProfileId;
        var tutor = await db.TutorProfiles
            .AsNoTracking()
            .AsSplitQuery()
            .Include(t => t.Educations)
            .Include(t => t.Certifications)
            .Include(t => t.Experiences)
            .Include(t => t.User)
            .Include(t => t.TutorSubjects)
                .ThenInclude(ts => ts.Subject)
                    .ThenInclude(s => s.Category)
            .Include(t => t.Services)
                .ThenInclude(s => s.Subject)
            .FirstOrDefaultAsync(t => t.Id == tutorProfileId, cancellationToken);

        if (tutor == null)
        {
            throw new NotFoundException("TutorProfile", tutorProfileId);
        }

        var isAdmin = currentUser.Role == UserRole.Admin;
        var isOwner = currentUser.UserId == tutor.UserId;
        var approvedApplication = await db.TutorApplications.AsNoTracking()
            .Where(a => a.UserId == tutor.UserId && a.Status == TutorApplicationStatus.Approved)
            .OrderByDescending(a => a.ReviewedAt)
            .FirstOrDefaultAsync(cancellationToken);
        var isApproved = approvedApplication is not null;

        var isEligible = isApproved && tutor.User.Status == AccountStatus.Active;

        if (!isEligible && !isOwner && !isAdmin)
        {
            throw new NotFoundException("TutorProfile", tutorProfileId);
        }

        var subjects = tutor.TutorSubjects
            .Where(ts => isOwner || isAdmin || ts.IsActive)
            .Select(ts => TutorSubjectMapper.ToDto(ts))
            .ToList();

        var services = tutor.Services
            .Where(s => isOwner || isAdmin || s.Status == ServiceStatus.Published)
            .Select(s => new ServiceSummaryDto(
                s.Id,
                s.Title,
                s.Subject.Name,
                s.TotalSessions,
                s.SessionDurationMinutes,
                s.Price,
                !string.IsNullOrWhiteSpace(s.TrialVideoUrl) || !string.IsNullOrWhiteSpace(s.TrialLessonUrl),
                s.LearningScope,
                s.ExpectedOutcome
            ))
            .ToList();

        var ratings = await db.Reviews.AsNoTracking()
            .Where(r => !r.IsRemoved && r.Enrollment.TutorProfileId == tutor.Id)
            .Select(r => r.Rating)
            .ToListAsync(cancellationToken);

        return new TutorProfileDto(
            Id: tutor.Id,
            UserId: tutor.UserId,
            FullName: tutor.User.FullName,
            AvatarUrl: tutor.User.AvatarUrl,
            Bio: tutor.Bio,
            Education: tutor.Educations.Where(e => e.Status == CredentialStatus.Approved)
                .OrderByDescending(e => e.ReviewedAt).ThenBy(e => e.Id).Select(e => e.Title).FirstOrDefault()
                ?? (tutor.Education == approvedApplication?.Education ? string.Empty : tutor.Education),
            ExperienceYears: tutor.ExperienceYears,
            RatingAvg: ratings.Count == 0 ? 0 : Math.Round((decimal)ratings.Average(), 2),
            TotalReviews: ratings.Count,
            Subjects: subjects,
            Services: services,
            IsVerified: isApproved,
            Credentials: TutorCredentialDto.Published(tutor, DateOnly.FromDateTime(clock?.UtcNow ?? DateTime.UtcNow)),
            Experiences: tutor.Experiences.OrderByDescending(x => x.StartDate).Select(Resume.ExperienceDto.From).ToList(),
            RatingDistribution: Enumerable.Range(1, 5).Select(star => ratings.Count(r => r == star)).ToList()
        );
    }
}
