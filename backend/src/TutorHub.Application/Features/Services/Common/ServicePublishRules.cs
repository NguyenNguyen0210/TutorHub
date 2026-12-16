using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Services.Common;

/// <summary>
/// Shared preconditions for making a service live on the marketplace
/// (used by both PublishService and ResumeService).
/// </summary>
internal static class ServicePublishRules
{
    internal static async Task EnsureCanGoLiveAsync(
        IAppDbContext context,
        Service service,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (service.TutorProfile.User.Status != AccountStatus.Active)
        {
            throw new ForbiddenException("Your user account is not active.");
        }

        var isApprovedTutor = await context.TutorApplications
            .AnyAsync(a => a.UserId == userId && a.Status == TutorApplicationStatus.Approved, cancellationToken);

        if (!isApprovedTutor)
        {
            throw new ForbiddenException("Only approved tutors can publish services.");
        }

        if (service.Subject == null || !service.Subject.IsActive)
        {
            throw new BadRequestException("Cannot publish service: the selected subject is no longer active.");
        }

        var hasActiveTutorSubject = await context.TutorSubjects
            .AnyAsync(ts => ts.TutorProfileId == service.TutorProfileId
                         && ts.SubjectId == service.SubjectId
                         && ts.IsActive, cancellationToken);

        if (!hasActiveTutorSubject)
        {
            throw new BadRequestException("Cannot publish service: the subject is not active in your teaching subjects list.");
        }

        if (string.IsNullOrWhiteSpace(service.Title) ||
            string.IsNullOrWhiteSpace(service.Description) ||
            service.TotalSessions <= 0 ||
            service.SessionDurationMinutes <= 0 ||
            service.Price <= 0)
        {
            throw new BadRequestException("Cannot publish service: required fields are missing or invalid.");
        }

        if (!EnrollmentSessionAllocator.HasPositiveSessionPrices(service.Price, service.TotalSessions))
        {
            throw new BadRequestException(
                $"Cannot publish service: price ({service.Price}) must be at least total sessions ({service.TotalSessions}) so every session has a positive price.");
        }
    }
}
