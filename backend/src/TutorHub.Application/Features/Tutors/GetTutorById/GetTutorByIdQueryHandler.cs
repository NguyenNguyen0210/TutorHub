using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Tutors.GetTutorById;

public class GetTutorByIdQueryHandler : IRequestHandler<GetTutorByIdQuery, TutorProfileDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ITutorProfileCacheService _cache;
    private readonly IServiceScopeFactory? _scopeFactory;

    public GetTutorByIdQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        ITutorProfileCacheService? cache = null,
        IServiceScopeFactory? scopeFactory = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _cache = cache ?? NoOpTutorProfileCacheService.Instance;
        _scopeFactory = scopeFactory;
    }

    public async Task<TutorProfileDto> Handle(GetTutorByIdQuery request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId;
        var isAdmin = _currentUserService.Role == UserRole.Admin;

        if (isAdmin)
        {
            return await LoadFromDbAsync(_context, request.TutorProfileId, isOwner: false, isAdmin: true, cancellationToken);
        }

        // Single lightweight PK projection checks existence, ownership, live public visibility,
        // and currently published service IDs (prevents anonymous 404 double queries, owner double loads,
        // and stale banned/suspended tutor or suspended service visibility while L1/L2 cache is warm).
        var access = await _context.TutorProfiles
            .AsNoTracking()
            .Where(t => t.Id == request.TutorProfileId)
            .Select(t => new
            {
                t.UserId,
                UserStatus = t.User.Status,
                IsApproved = t.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved),
                PublishedServiceIds = t.Services
                    .Where(s => s.Status == ServiceStatus.Published)
                    .Select(s => s.Id)
                    .ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (access == null)
        {
            throw new NotFoundException("TutorProfile", request.TutorProfileId);
        }

        var isOwner = currentUserId.HasValue && access.UserId == currentUserId.Value;
        if (isOwner)
        {
            return await LoadFromDbAsync(_context, request.TutorProfileId, isOwner: true, isAdmin: false, cancellationToken);
        }

        if (!access.IsApproved || access.UserStatus != AccountStatus.Active)
        {
            throw new NotFoundException("TutorProfile", request.TutorProfileId);
        }

        // Public view: HybridCache supplies its own CancellationToken and runs against an isolated
        // DI scope so canceling caller #1 never disposes the DbContext for stampede waiter #2.
        var dto = await _cache.GetTutorProfileAsync(
            request.TutorProfileId,
            async factoryCt =>
            {
                if (_scopeFactory != null)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var scopedDb = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
                    return await LoadFromDbAsync(scopedDb, request.TutorProfileId, isOwner: false, isAdmin: false, factoryCt);
                }

                return await LoadFromDbAsync(_context, request.TutorProfileId, isOwner: false, isAdmin: false, factoryCt);
            },
            cancellationToken);

        var publishedIds = access.PublishedServiceIds.ToHashSet();
        if (dto.Services.Any(s => !publishedIds.Contains(s.Id)))
        {
            return dto with { Services = dto.Services.Where(s => publishedIds.Contains(s.Id)).ToList() };
        }

        return dto;
    }

    private static async Task<TutorProfileDto> LoadFromDbAsync(
        IAppDbContext db,
        Guid tutorProfileId,
        bool isOwner,
        bool isAdmin,
        CancellationToken cancellationToken)
    {
        var tutor = await db.TutorProfiles
            .AsNoTracking()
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
            Education: tutor.Education,
            ExperienceYears: tutor.ExperienceYears,
            RatingAvg: ratings.Count == 0 ? 0 : Math.Round((decimal)ratings.Average(), 2),
            TotalReviews: ratings.Count,
            Subjects: subjects,
            Services: services,
            IsVerified: isApproved,
            Credentials: TutorCredentialDto.FromApplication(approvedApplication),
            RatingDistribution: Enumerable.Range(1, 5).Select(star => ratings.Count(r => r == star)).ToList()
        );
    }
}
