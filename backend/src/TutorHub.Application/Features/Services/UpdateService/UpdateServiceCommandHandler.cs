using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Services.UpdateService;

public class UpdateServiceCommandHandler : IRequestHandler<UpdateServiceCommand, ServiceDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;

    public UpdateServiceCommandHandler(
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
    }

    public async Task<ServiceDto> Handle(UpdateServiceCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var service = await _context.Services
            .Include(s => s.TutorProfile)
            .Include(s => s.Subject)
                .ThenInclude(sub => sub.Category)
            .FirstOrDefaultAsync(s => s.Id == request.ServiceId, cancellationToken);

        if (service == null)
        {
            throw new NotFoundException("Service", request.ServiceId);
        }

        if (service.TutorProfile.UserId != userId)
        {
            throw new ForbiddenException("You do not have permission to update this service.");
        }

        // Commercial invariants check when Published.
        // ShortDescription/Tags/CoverImageUrl follow the same lock rule as
        // price/sessions: editable while Draft/Unpublished/Paused, frozen while
        // Published (unpublish or pause first).
        if (service.Status == ServiceStatus.Published)
        {
            var isChangingCommercialTerms =
                (request.TotalSessions.HasValue && request.TotalSessions.Value != service.TotalSessions) ||
                (request.SessionDurationMinutes.HasValue && request.SessionDurationMinutes.Value != service.SessionDurationMinutes) ||
                (request.Price.HasValue && request.Price.Value != service.Price);

            var isChangingShowcaseFields =
                (request.ShortDescription != null && request.ShortDescription != service.ShortDescription) ||
                (request.Tags != null && ServiceDtoMapper.SerializeTags(request.Tags) != service.TagsJson) ||
                (request.CoverImageUrl != null && request.CoverImageUrl != service.CoverImageUrl);

            if (isChangingCommercialTerms || isChangingShowcaseFields)
            {
                throw new ConflictException("Cannot modify commercial terms or showcase fields (short description, tags, cover image) of a published service. Please unpublish or pause the service first.");
            }
        }

        // Apply updates
        if (!string.IsNullOrWhiteSpace(request.Title))
            service.Title = request.Title;

        if (!string.IsNullOrWhiteSpace(request.Description))
            service.Description = request.Description;

        if (request.ShortDescription != null)
            service.ShortDescription = request.ShortDescription;

        if (request.Tags != null)
            service.TagsJson = ServiceDtoMapper.SerializeTags(request.Tags);

        if (request.LearningScope != null)
            service.LearningScope = request.LearningScope;

        if (request.ExpectedOutcome != null)
            service.ExpectedOutcome = request.ExpectedOutcome;

        if (request.TotalSessions.HasValue)
            service.TotalSessions = request.TotalSessions.Value;

        if (request.SessionDurationMinutes.HasValue)
            service.SessionDurationMinutes = request.SessionDurationMinutes.Value;

        if (request.Price.HasValue)
            service.Price = request.Price.Value;

        if ((request.Price.HasValue || request.TotalSessions.HasValue) &&
            !EnrollmentSessionAllocator.HasPositiveSessionPrices(service.Price, service.TotalSessions))
        {
            throw new BadRequestException(
                $"Price ({service.Price}) must be at least total sessions ({service.TotalSessions}) so every session has a positive price.");
        }

        if (request.TrialLessonUrl != null)
            service.TrialLessonUrl = request.TrialLessonUrl;

        if (request.TrialVideoUrl != null)
            service.TrialVideoUrl = request.TrialVideoUrl;

        if (request.CoverImageUrl != null)
            service.CoverImageUrl = request.CoverImageUrl;

        // Validate effective (post-merge) curriculum against effective TotalSessions,
        // covering partial updates where only TotalSessions or only Curriculum is supplied.
        if (request.TotalSessions.HasValue || request.Curriculum != null)
        {
            var effectiveIndexes = request.Curriculum != null
                ? request.Curriculum.Select(i => i.SessionIndex).ToList()
                : ServiceDtoMapper.ParseCurriculum(service.CurriculumJson).Select(i => i.SessionIndex).ToList();

            if (effectiveIndexes.Count > service.TotalSessions)
            {
                throw new BadRequestException(
                    $"Curriculum cannot have more items ({effectiveIndexes.Count}) than total sessions ({service.TotalSessions}).");
            }

            if (effectiveIndexes.Any(index => index < 1 || index > service.TotalSessions))
            {
                throw new BadRequestException(
                    $"Curriculum session indexes must be between 1 and total sessions ({service.TotalSessions}).");
            }

            if (effectiveIndexes.Distinct().Count() != effectiveIndexes.Count)
            {
                throw new BadRequestException("Curriculum session indexes must be unique.");
            }
        }

        // Marketing content (same Published treatment as Description): editable
        // in every status, including Published. Null means "no change".
        if (request.Curriculum != null)
        {
            service.CurriculumJson = ServiceDtoMapper.SerializeCurriculum(request.Curriculum, service.SessionDurationMinutes);
        }

        if (request.TargetAudience != null)
            service.TargetAudienceJson = ServiceDtoMapper.SerializeStringList(request.TargetAudience);

        if (request.Prerequisites != null)
            service.PrerequisitesJson = ServiceDtoMapper.SerializeStringList(request.Prerequisites);

        if (request.Faqs != null)
            service.FaqsJson = ServiceDtoMapper.SerializeFaqs(request.Faqs);

        service.UpdatedAt = _clock.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);

        return ServiceDtoMapper.FromService(
            service,
            service.Subject.Name,
            service.Subject.Category.Name
        );
    }
}

